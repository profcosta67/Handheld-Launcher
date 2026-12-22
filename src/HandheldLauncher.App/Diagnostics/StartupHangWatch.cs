using System;
using System.Threading;
using Avalonia.Threading;

namespace HandheldLauncher.App.Diagnostics;

/// <summary>
/// 0.32 (17/12, beta.116): duas vezes no mesmo dia a PRIMEIRA abertura depois de uma atualização
/// parou de logar logo após o ícone da bandeja (janela em branco, sem relatório de falha). Este vigia
/// roda só nos primeiros 3 minutos: a cada 2 s pede à tela uma resposta; se ela não vier em 4 s, anota
/// há quanto tempo a tela está parada — assim o próximo log mostra se foi
/// travamento da tela (e por quanto tempo) ou se o processo foi encerrado de fora.
/// </summary>
internal static class StartupHangWatch
{
    private static int _started;

    public static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            _exiting = true;
            DebugLog.Write($"[VIGIA-ABERTURA] Processo encerrando (ProcessExit) {Environment.TickCount64 - _t0} ms depois do início do vigia.");
            DebugLog.Flush(); // o Flush do próprio log já rodou antes deste aviso
        };
        var t = new Thread(Run) { IsBackground = true, Name = "StartupHangWatch" };
        t.Start();
    }

    private static readonly long _t0 = Environment.TickCount64;
    private static volatile bool _exiting;

    /// <summary>O aplicativo está fechando: a tela para de responder e isso é normal.</summary>
    public static void Stop() => _exiting = true;

    private static void Run()
    {
        var limit = _t0 + 180_000;
        long hungSince = 0;
        while (!_exiting && Environment.TickCount64 < limit)
        {
            Thread.Sleep(2000);
            try
            {
                var answered = new ManualResetEventSlim(false);
                Dispatcher.UIThread.Post(() => answered.Set(), DispatcherPriority.Background); // depois do desenho: tela presa desenhando também conta
                if (answered.Wait(4000))
                {
                    if (hungSince != 0)
                        DebugLog.Write($"[VIGIA-ABERTURA] A tela voltou a responder depois de ~{(Environment.TickCount64 - hungSince) / 1000} s parada.");
                    hungSince = 0;
                }
                else if (!_exiting)
                {
                    if (hungSince == 0) hungSince = Environment.TickCount64 - 4000;
                    DebugLog.Write($"[VIGIA-ABERTURA] Tela SEM responder há ~{(Environment.TickCount64 - hungSince) / 1000} s ({(Environment.TickCount64 - _t0) / 1000} s depois do início do vigia).");
                }
            }
            catch (Exception ex) { DebugLog.Swallowed(ex); }
        }
    }
}
