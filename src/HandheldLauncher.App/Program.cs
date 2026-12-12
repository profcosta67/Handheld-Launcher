using System;
using System.Diagnostics;
using System.IO;
using Avalonia;
using HandheldLauncher.App.Diagnostics;
using HandheldLauncher.App.Platform;
using Velopack;
using HandheldLauncher.Services.HidHide;

namespace HandheldLauncher.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // v0.24.3-beta.6: autoteste de arranque sem janela (`--selftest`). Fica
        // antes de tudo o resto para não disputar mutex nem tocar em Velopack.
        // O CI Linux corre isto sobre o pacote instalado: no beta.5 o pacote foi
        // publicado e instalado com sucesso mas o binário morria no arranque
        // porque faltava uma assembly (LibreHardwareMonitorLib). Ver
        // Diagnostics/StartupSelfTest.cs.
        if (args.Length > 0 && args[0] == HandheldLauncher.App.Diagnostics.StartupSelfTest.Argument)
        {
            Environment.Exit(HandheldLauncher.App.Diagnostics.StartupSelfTest.Run());
        }

        // 18/11: modo tarefa do Windows (--acordar-controle), registrado por
        // Platform/ControllerWakeTask: roda na INICIALIZAÇÃO, antes do login, só para mandar ao
        // controle do Legion o pedido "liga a saída XInput" (controle mudo na tela da senha).
        // Fica aqui no começo: não abre janela, não disputa mutex, não toca no Velopack.
        if (args.Length > 0 && args[0] == HandheldLauncher.App.Platform.ControllerWakeTask.Argument)
        {
            Environment.Exit(HandheldLauncher.App.Platform.ControllerWakeTask.RunFromTask());
        }

        // O Velopack precisa processar primeiro install/update/uninstall.
        VelopackApp.Build()
            .OnAfterInstallFastCallback((version) =>
            {
                var scriptPath = Path.Combine(AppContext.BaseDirectory, "InstallTask.ps1");
                if (!File.Exists(scriptPath)) return;

                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptPath}\" -SkipReboot",
                        CreateNoWindow = true,
                        UseShellExecute = false,
                    };
                    using var process = Process.Start(psi);
                    if (process is null)
                    {
                        Console.Error.WriteLine("Não foi possível iniciar InstallTask.ps1.");
                        return;
                    }

                    if (!process.WaitForExit(30000))
                    {
                        process.Kill(entireProcessTree: true);
                        Console.Error.WriteLine("InstallTask.ps1 excedeu o limite de 30 segundos.");
                    }
                    else if (process.ExitCode != 0)
                    {
                        Console.Error.WriteLine($"InstallTask.ps1 terminou com código {process.ExitCode}.");
                    }
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"Erro ao executar InstallTask.ps1: {ex.Message}");
                }
            })
            .Run();

        // Processo ajudante do GameInput (L3+R3 com o jogo na frente) — o
        // mesmo exe, aberto por GameInputHelper.StartHelperProcess() com
        // "--gameinput-helper <pid>". Sai daqui antes de qualquer outra
        // coisa (mutex de instância única, janela): não é uma abertura do
        // launcher, é o processo ajudante escutando o combo em segundo
        // plano enquanto o jogo está em primeiro plano. Ver Input/GameInputHelper.
        //
        // v0.16.2: esse despacho existia desde a v0.6.3 (commit e7d3773) mas
        // foi perdido na reescrita completa deste Main() em c3ef109 (v0.13.7,
        // 31/10) e nunca foi restaurado. Sem ele, o processo ajudante sempre
        // perdia a disputa do mutex de instância única contra o launcher
        // principal já aberto, caía direto no NotifyExistingInstance() lá
        // embaixo (que restaura a janela principal da bandeja — o "segundo
        // popup" maior que aparecia e sumia logo, relatado pelo usuário) e
        // saía sem nunca chegar a rodar — por isso o Quick Settings parava
        // de responder ao L3+R3 assim que um jogo era aberto.
        if (args.Length > 0 && args[0] == HandheldLauncher.App.Input.GameInputHelper.Argument)
        {
            HandheldLauncher.App.Diagnostics.CrashReport.Install("ajudante");
            HandheldLauncher.App.Input.GameInputHelper.RunHelper(args);
            return;
        }

        // v0.24: elevação SOB PEDIDO (ver Platform/ElevationService). O launcher
        // corre sem administrador; quando uma ação precisa de privilégios ele
        // reabre este MESMO exe com "--elevated-task <ação>" e o verbo "runas".
        // Esta instância faz só a tarefa e sai — tem de ser ANTES do mutex de
        // instância única (e antes do CrashReport), senão perdia a disputa e só
        // trazia a janela já aberta para a frente.
#if WINDOWS
        // 0.31: ajudante privilegiado (sem janela; antes do mutex de instância única).
        if (args.Length > 0 && args[0] == HandheldLauncher.App.Platform.PrivilegedHelper.Argument)
        {
            HandheldLauncher.App.Diagnostics.CrashReport.Install("ajudante-privilegiado");
            Environment.Exit(HandheldLauncher.App.Platform.PrivilegedHelper.Run(args));
        }
#endif

        if (ElevationService.TryRunTask(args, out var elevationExitCode))
        {
            Environment.Exit(elevationExitCode);
        }

        // 🟢 CORREÇÃO BUG 1: Se estamos reiniciando (layout picker), espera o
        // processo antigo morrer ANTES de disputar o mutex. Sem isso, o novo
        // processo perde o mutex e sai, deixando o usuário sem launcher.
        // v0.16.4: relatório de crash local (erros não tratados → arquivo).
        HandheldLauncher.App.Diagnostics.CrashReport.Install("launcher");

        LauncherRestart.WaitForPreviousInstance(args);

        // Uma tarefa automática que já esteja em execução não deve abrir
        // uma segunda janela nem disputar o foco com a instância existente.
        if (WatchdogGate.ShouldExitImmediately(args))
            return;

        // v0.25.3: no reinício (--relaunch-after) o mutex pode continuar ocupado
        // por uns instantes enquanto o processo antigo termina. Antes, uma única
        // tentativa fazia o novo processo sair e o launcher ficava fechado.
        var relaunch = LauncherRestart.IsRelaunch(args);
        var acquired = false;
        var attempts = relaunch ? 40 : 1;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            if (SingleInstance.TryAcquire()) { acquired = true; break; }
            if (attempt == 0 && relaunch)
                DebugLog.Write("[STARTUP] Mutex ocupado durante o reinício; a aguardar a instância anterior.");
            Thread.Sleep(250);
        }

        if (!acquired)
        {
            if (relaunch) LauncherRestart.ClearRestarting();
            // 12/12: a tarefa automática (--watchdog, ~20 s após o login) com o launcher já aberto só
            // sai — antes ela "avisava" a janela existente, que vinha para a frente (até por cima de jogo).
            if (args.Any(a => string.Equals(a, "--watchdog", StringComparison.OrdinalIgnoreCase)))
            {
                DebugLog.Write("[STARTUP] Abertura automática: o launcher já está aberto — nada a fazer.");
                return;
            }
            DebugLog.Write("[STARTUP] Já existe um launcher aberto — esta abertura só avisou a janela existente e saiu.");
            SingleInstance.NotifyExistingInstance();
            return;
        }

        if (relaunch) LauncherRestart.ClearRestarting();

        // v0.25.9: quem abriu o launcher e se está elevado (diagnóstico do admin).
        StartupDiagnostics.LogLaunchContext(args);
        HandheldLauncher.App.Diagnostics.StartupTimeline.Mark("processo pronto, antes da interface");

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont() // v0.16.4: fonte "Limpa (Inter)", do pacote Avalonia.Fonts.Inter
            .LogToTrace();
}