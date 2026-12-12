using System.Runtime.InteropServices;
using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.App.Platform;

/// <summary>
/// 0.30 — Recursos do driver AMD (Adrenalin) pelo ADLX, a API oficial da AMD para programas
/// (amdadlx64.dll, instalada com o driver; SDK MIT em github.com/GPUOpen-LibrariesAndSDKs/ADLX).
/// Só as interfaces em C do SDK, chamadas por ponteiro de função — nenhum código da AMD copiado.
///
/// Recursos: AMD Fluid Motion Frames (geração de quadros), Anti-Lag, Chill, Image Sharpening,
/// Radeon Super Resolution e o FSR pelo driver (FSR 4.1 no lugar do FSR 3.1 dos jogos). Todos são ajustes GLOBAIS do driver (os mesmos da aba
/// "Placa gráfica" do Adrenalin).
///
/// Tudo em melhor esforço: sem driver AMD, driver antigo ou qualquer erro, <see cref="Available"/>
/// fica false, os botões aparecem indisponíveis e nada trava. Chamadas serializadas por um lock.
/// </summary>
internal static unsafe class AmdGraphics
{
    public enum Feature { FluidMotionFrames, AntiLag, Chill, Sharpening, SuperResolution, FsrUpgrade }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string fileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern IntPtr GetProcAddress(IntPtr module, string procName);

    // ADLX 2.0.0.125 (ADLXVersion.h do SDK): MAJOR<<48 | MINOR<<32 | RELEASE<<16 | BUILD.
    private const ulong AdlxVersion = (2UL << 48) | (0UL << 32) | (0UL << 16) | 125UL;

    // Posições nas tabelas de funções (vtables em C do SDK: ISystem.h, I3DSettings*.h, ICollections.h).
    private const int SystemGetGpus = 1, SystemGet3DSettingsServices = 7;
    private const int IfaceRelease = 1, IfaceQueryInterface = 2;
    private const int ListSize = 3, GpuListAt = 11;
    private const int SvcGetAntiLag = 3, SvcGetChill = 4, SvcGetImageSharpening = 6, SvcGetRsr = 14, Svc1GetAfmf = 17;
    private const int Svc3GetFsr = 19;   // I3DSettings3.h: GetFidelityFXSuperResolution(gpu, ...)
    private const int FeatIsSupported = 3, FeatIsEnabled = 4;

    private static readonly object Gate = new();
    private static bool _tried;
    private static IntPtr _system, _services, _services1, _services3, _gpu;
    private static IntPtr _module;
    private static bool _reinitTried;

    /// <summary>Motivo de não estar disponível (para o log e a tela).</summary>
    public static string Status { get; private set; } = "não verificado";

    public static bool Available
    {
        get { lock (Gate) { EnsureInit(); return _services != IntPtr.Zero; } }
    }

    /// <summary>
    /// Ligado? null = não deu para ler. 11/12: lê mesmo quando o driver diz "não suportado agora"
    /// — o RSR fica "não suportado" fora do jogo mas continua LIGADO, e isso deixava a Nitidez
    /// cinza sem o launcher perceber o RSR ligado.
    /// </summary>
    public static bool? IsEnabled(Feature feature)
    {
        lock (Gate)
        {
            EnsureInit();
            var obj = Acquire(feature);
            if (obj == IntPtr.Zero) return null;
            try
            {
                byte enabled = 0;
                return Ok(BoolGetter(obj, FeatIsEnabled)(obj, &enabled)) ? enabled != 0 : null;
            }
            catch (Exception ex) { DebugLog.Write($"[AMD] Erro lendo {feature}: {ex.Message}"); return null; }
            finally { Release(obj); }
        }
    }

    /// <summary>O driver diz que o recurso pode ser usado agora? null = não deu para ler.</summary>
    public static bool? IsSupported(Feature feature)
    {
        lock (Gate)
        {
            EnsureInit();
            var obj = Acquire(feature);
            if (obj == IntPtr.Zero) return null;
            try
            {
                byte supported = 0;
                return Ok(BoolGetter(obj, FeatIsSupported)(obj, &supported)) ? supported != 0 : null;
            }
            catch (Exception ex) { DebugLog.Write($"[AMD] Erro lendo suporte de {feature}: {ex.Message}"); return null; }
            finally { Release(obj); }
        }
    }

    /// <summary>Liga/desliga e confere lendo de novo. True se o driver ficou como pedido.</summary>
    /// <summary>
    /// Liga/desliga um recurso. O AFMF só muda com o Adrenalin rodando (11/12): se o driver recusar
    /// e o Adrenalin estiver fechado, abre ele em segundo plano — FORA da trava do driver — e tenta
    /// de novo. <paramref name="allowLaunch"/> = false na thread da tela (nunca espera o Adrenalin abrir).
    /// </summary>
    public static bool SetEnabled(Feature feature, bool on, bool allowLaunch = true)
    {
        var ok = SetEnabledCore(feature, on);
        if (!ok && allowLaunch && feature == Feature.FluidMotionFrames && !AdrenalinHost.IsRunning())
        {
            DebugLog.Write("[AMD] AFMF recusado com o Adrenalin fechado: abrindo o Adrenalin em segundo plano.");
            if (AdrenalinHost.EnsureRunning()) ok = SetEnabledCore(feature, on);
        }
        return ok;
    }

    private static bool SetEnabledCore(Feature feature, bool on)
    {
        lock (Gate)
        {
            EnsureInit();
            var obj = Acquire(feature);
            if (obj == IntPtr.Zero) return false;
            try
            {
                byte supported = 0;
                // Desligar sempre é tentado (um recurso ligado pode estar "não suportado agora").
                if (on && (!Ok(BoolGetter(obj, FeatIsSupported)(obj, &supported)) || supported == 0))
                {
                    DebugLog.Write($"[AMD] {feature} não é suportado agora por este driver/aparelho.");
                    return false;
                }
                var set = (delegate* unmanaged[Stdcall]<IntPtr, byte, int>)VtblSlot(obj, SetEnabledSlot(feature));
                var r = set(obj, on ? (byte)1 : (byte)0);
                byte now = 0;
                var ok = Ok(r) && Ok(BoolGetter(obj, FeatIsEnabled)(obj, &now)) && (now != 0) == on;
                if (!ok)
                {
                    // 11/12 (beta.89): o AFMF respondeu ADLX_FAIL (3). O driver pode aplicar com atraso:
                    // espera, tenta mais uma vez e confere de novo; e anota o que o driver diz do AFMF 2.
                    if (feature == Feature.FluidMotionFrames) LogAfmfDetails(obj);
                    Thread.Sleep(700);
                    BoolGetter(obj, FeatIsEnabled)(obj, &now);
                    if ((now != 0) != on)
                    {
                        r = set(obj, on ? (byte)1 : (byte)0);
                        Thread.Sleep(300);
                        BoolGetter(obj, FeatIsEnabled)(obj, &now);
                    }
                    ok = (now != 0) == on;
                }
                if (!ok && !_reinitTried)
                {
                    // 11/12 (beta.91): com o launcher aberto pelo Windows logo no início da sessão, o
                    // ADLX lia tudo mas recusava mudar o AFMF (ADLX_FAIL), o Anti-Lag mudava normal.
                    // Reinicia a conversa com o driver uma vez e tenta de novo.
                    Release(obj);
                    obj = IntPtr.Zero;
                    _reinitTried = true;
                    DebugLog.Write($"[AMD] {feature}: o driver recusou; reiniciando o ADLX e tentando de novo.");
                    Reinit();
                    obj = Acquire(feature);
                    if (obj != IntPtr.Zero)
                    {
                        var set2 = (delegate* unmanaged[Stdcall]<IntPtr, byte, int>)VtblSlot(obj, SetEnabledSlot(feature));
                        r = set2(obj, on ? (byte)1 : (byte)0);
                        Thread.Sleep(300);
                        BoolGetter(obj, FeatIsEnabled)(obj, &now);
                        ok = (now != 0) == on;
                        if (ok) _reinitTried = false;   // deu certo: numa próxima recusa pode reiniciar de novo
                    }
                }
                DebugLog.Write($"[AMD] {feature} → {(on ? "ligado" : "desligado")}: {(ok ? "ok" : $"falhou (código {r}, agora {(now != 0 ? "ligado" : "desligado")})")}");
                return ok;
            }
            catch (Exception ex) { DebugLog.Write($"[AMD] Erro mudando {feature}: {ex.Message}"); return false; }
            finally { Release(obj); }
        }
    }

    private const int SystemGetPerfServices = 9, PerfGetCurrentFps = 20, FpsValue = 4;
    private static long _fpsAtTicks;
    private static int _fpsCached = -1;   // -1 = sem leitura

    /// <summary>
    /// Para o HUD: ligado? sem esperar — se o driver estiver ocupado (troca em andamento), null.
    /// </summary>
    public static bool? TryIsEnabledNoWait(Feature feature)
    {
        if (!Monitor.TryEnter(Gate)) return null;
        try { return _tried ? IsEnabled(feature) : null; }
        finally { Monitor.Exit(Gate); }
    }

    /// <summary>
    /// FPS que o driver informa (com o AFMF, inclui os quadros gerados). O driver só informa em
    /// tela cheia exclusiva e a leitura é lenta: guardado por 2 s. Null = sem leitura.
    /// </summary>
    public static int? CurrentDriverFps()
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _fpsAtTicks) < 2000) return Cached();
        // Thread do HUD: nunca espera o driver (uma troca do AFMF pode levar centenas de ms),
        // e não é ela quem inicia o ADLX.
        if (!Monitor.TryEnter(Gate)) return Cached();
        try
        {
            if (now - _fpsAtTicks < 2000) return Cached();
            Interlocked.Exchange(ref _fpsAtTicks, now);
            Volatile.Write(ref _fpsCached, -1);
            if (!_tried || _system == IntPtr.Zero) return null;
            IntPtr perf = IntPtr.Zero, fps = IntPtr.Zero;
            try
            {
                if (!Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VtblSlot(_system, SystemGetPerfServices))(_system, &perf)) || perf == IntPtr.Zero) return null;
                if (!Ok(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VtblSlot(perf, PerfGetCurrentFps))(perf, &fps)) || fps == IntPtr.Zero) return null;
                int value = 0;
                if (Ok(((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)VtblSlot(fps, FpsValue))(fps, &value)) && value > 0 && value < 1000)
                    Volatile.Write(ref _fpsCached, value);
                return Cached();
            }
            catch (Exception ex) { DebugLog.Swallowed(ex); return null; }
            finally { Release(fps); Release(perf); }
        }
        finally { Monitor.Exit(Gate); }
    }

    private static int? Cached() => Volatile.Read(ref _fpsCached) is var v && v > 0 ? v : null;

    /// <summary>Diagnóstico do AFMF 2 (IADLX3DAMDFluidMotionFrames1): algoritmo, busca, desempenho, resposta rápida.</summary>
    private static void LogAfmfDetails(IntPtr afmf)
    {
        try
        {
            IntPtr afmf1 = IntPtr.Zero;
            int r;
            fixed (char* iid = "IADLX3DAMDFluidMotionFrames1")
                r = ((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr*, int>)VtblSlot(afmf, IfaceQueryInterface))(afmf, iid, &afmf1);
            if (!Ok(r) || afmf1 == IntPtr.Zero) { DebugLog.Write($"[AMD] AFMF 2: interface não disponível (código {r})."); return; }
            try
            {
                byte algoSupported = 0;
                var ra = BoolGetter(afmf1, 6)(afmf1, &algoSupported);              // IsSupportedAlgorithm
                int algo = -1, search = -1, perf = -1, fast = -1;
                var rg = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)VtblSlot(afmf1, 7))(afmf1, &algo);    // GetAlgorithm
                var rs = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)VtblSlot(afmf1, 9))(afmf1, &search);  // GetSearchMode
                var rp = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)VtblSlot(afmf1, 11))(afmf1, &perf);   // GetPerformanceMode
                var rf = ((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)VtblSlot(afmf1, 13))(afmf1, &fast);   // GetFastMotionResponse
                DebugLog.Write($"[AMD] AFMF 2: algoritmo suportado={algoSupported} ({ra}), algoritmo={algo} ({rg}), busca={search} ({rs}), desempenho={perf} ({rp}), resposta rápida={fast} ({rf}).");
            }
            finally { Release(afmf1); }
        }
        catch (Exception ex) { DebugLog.Write($"[AMD] AFMF 2: diagnóstico falhou: {ex.Message}"); }
    }

    // ----------------------------------------------------------------- interno

    private static int SetEnabledSlot(Feature f) => f switch
    {
        // IsSupported=3, IsEnabled=4, depois cada interface tem a sua ordem (I3DSettings.h / I3DSettings1.h)
        Feature.FluidMotionFrames => 5,   // IsSupported, IsEnabled, SetEnabled
        Feature.AntiLag => 5,             // IsSupported, IsEnabled, SetEnabled
        Feature.SuperResolution => 5,     // IsSupported, IsEnabled, SetEnabled, GetSharpnessRange...
        Feature.FsrUpgrade => 5,          // IsSupported, IsEnabled, SetEnabled (IADLX3DFidelityFXSuperResolution)
        Feature.Sharpening => 7,          // ..., GetSharpnessRange, GetSharpness, SetEnabled, SetSharpness
        Feature.Chill => 8,               // ..., GetFPSRange, GetMinFPS, GetMaxFPS, SetEnabled, SetMinFPS, SetMaxFPS
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };

    /// <summary>Solta tudo, encerra o ADLX e inicia de novo (com o lock já tomado).</summary>
    private static void Reinit()
    {
        try
        {
            Release(_services3); Release(_services1); Release(_services); Release(_gpu);
            _services3 = _services1 = _services = _gpu = IntPtr.Zero;
            if (_module != IntPtr.Zero && GetProcAddress(_module, "ADLXTerminate") is var term && term != IntPtr.Zero)
            {
                var r = ((delegate* unmanaged[Cdecl]<int>)term)();
                DebugLog.Write($"[AMD] ADLX encerrado (código {r}).");
            }
        }
        catch (Exception ex) { DebugLog.Write($"[AMD] Erro ao encerrar o ADLX: {ex.Message}"); }
        _system = IntPtr.Zero;
        Interlocked.Exchange(ref _fpsAtTicks, 0);
        _tried = false;
        EnsureInit();
    }

    private static void EnsureInit()
    {
        if (_tried) return;
        _tried = true;
        if (!OperatingSystem.IsWindows()) { Status = "não é Windows"; return; }
        try
        {
            var module = LoadLibraryW("amdadlx64.dll");
            _module = module;
            if (module == IntPtr.Zero) { Status = "driver AMD sem ADLX (amdadlx64.dll não encontrado)"; Log(); return; }

            var init = GetProcAddress(module, "ADLXInitialize");
            var initOld = GetProcAddress(module, "ADLXInitializeWithIncompatibleDriver");
            IntPtr system = IntPtr.Zero;
            var r = -1;
            if (init != IntPtr.Zero) r = ((delegate* unmanaged[Cdecl]<ulong, IntPtr*, int>)init)(AdlxVersion, &system);
            if (!Ok(r) && initOld != IntPtr.Zero)
                r = ((delegate* unmanaged[Cdecl]<ulong, IntPtr*, int>)initOld)(AdlxVersion, &system);
            if (!Ok(r) || system == IntPtr.Zero) { Status = $"ADLX não iniciou (código {r})"; Log(); return; }
            _system = system;

            IntPtr services = IntPtr.Zero;
            r = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VtblSlot(system, SystemGet3DSettingsServices))(system, &services);
            if (!Ok(r) || services == IntPtr.Zero) { Status = $"serviço 3D do ADLX indisponível (código {r})"; Log(); return; }

            IntPtr list = IntPtr.Zero;
            r = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VtblSlot(system, SystemGetGpus))(system, &list);
            if (!Ok(r) || list == IntPtr.Zero) { Release(services); Status = $"nenhuma GPU AMD (código {r})"; Log(); return; }
            try
            {
                var size = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)VtblSlot(list, ListSize))(list);
                if (size == 0) { Release(services); Status = "nenhuma GPU AMD"; Log(); return; }
                IntPtr gpu = IntPtr.Zero;
                r = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)VtblSlot(list, GpuListAt))(list, 0, &gpu);
                if (!Ok(r) || gpu == IntPtr.Zero) { Release(services); Status = $"GPU AMD não lida (código {r})"; Log(); return; }
                _gpu = gpu;
            }
            finally { Release(list); }

            // AFMF fica na versão 1 do serviço 3D (driver mais novo).
            IntPtr services1 = IntPtr.Zero;
            fixed (char* iid = "IADLX3DSettingsServices1")
            {
                r = ((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr*, int>)VtblSlot(services, IfaceQueryInterface))(services, iid, &services1);
            }
            _services1 = Ok(r) ? services1 : IntPtr.Zero;

            // FSR 4 pelo driver (troca o FSR 3.1 dos jogos) fica na versão 3 do serviço 3D.
            IntPtr services3 = IntPtr.Zero;
            fixed (char* iid3 = "IADLX3DSettingsServices3")
            {
                r = ((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr*, int>)VtblSlot(services, IfaceQueryInterface))(services, iid3, &services3);
            }
            _services3 = Ok(r) ? services3 : IntPtr.Zero;
            _services = services;
            Status = (_services1 != IntPtr.Zero ? "ok" : "ok (driver sem AMD Fluid Motion Frames no ADLX)")
                     + (_services3 != IntPtr.Zero ? "" : "; sem FSR pelo driver");
            Log();
        }
        catch (Exception ex)
        {
            Status = $"erro ao iniciar o ADLX: {ex.Message}";
            _services = IntPtr.Zero;
            Log();
        }
    }

    private static void Log() => DebugLog.Write($"[AMD] ADLX: {Status}");

    private static IntPtr Acquire(Feature feature)
    {
        if (_services == IntPtr.Zero) return IntPtr.Zero;
        IntPtr obj = IntPtr.Zero;
        int r;
        switch (feature)
        {
            case Feature.FluidMotionFrames:
                if (_services1 == IntPtr.Zero) return IntPtr.Zero;
                r = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VtblSlot(_services1, Svc1GetAfmf))(_services1, &obj);
                break;
            case Feature.FsrUpgrade:
                if (_services3 == IntPtr.Zero || _gpu == IntPtr.Zero) return IntPtr.Zero;
                r = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)VtblSlot(_services3, Svc3GetFsr))(_services3, _gpu, &obj);
                break;
            case Feature.SuperResolution:
                r = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)VtblSlot(_services, SvcGetRsr))(_services, &obj);
                break;
            default:
                var slot = feature switch
                {
                    Feature.AntiLag => SvcGetAntiLag,
                    Feature.Chill => SvcGetChill,
                    Feature.Sharpening => SvcGetImageSharpening,
                    _ => -1,
                };
                if (slot < 0 || _gpu == IntPtr.Zero) return IntPtr.Zero;
                r = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)VtblSlot(_services, slot))(_services, _gpu, &obj);
                break;
        }
        return Ok(r) ? obj : IntPtr.Zero;
    }

    private static void Release(IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        try { ((delegate* unmanaged[Stdcall]<IntPtr, int>)VtblSlot(obj, IfaceRelease))(obj); }
        catch (Exception ex) { DebugLog.Swallowed(ex); }
    }

    private static IntPtr VtblSlot(IntPtr obj, int slot) => (*(IntPtr**)obj)[slot];

    /// <summary>Função "(this, adlx_bool*) → ADLX_RESULT" na posição <paramref name="slot"/> (adlx_bool = 1 byte).</summary>
    private static delegate* unmanaged[Stdcall]<IntPtr, byte*, int> BoolGetter(IntPtr obj, int slot)
        => (delegate* unmanaged[Stdcall]<IntPtr, byte*, int>)VtblSlot(obj, slot);

    // ADLX_SUCCEEDED: OK(0), ALREADY_ENABLED(1), ALREADY_INITIALIZED(2).
    private static bool Ok(int r) => r is 0 or 1 or 2;
}
