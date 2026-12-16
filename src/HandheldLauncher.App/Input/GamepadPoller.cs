using HandheldLauncher.App.Diagnostics;

namespace HandheldLauncher.App.Input;

public enum GamepadAction
{
    MoveLeft,
    MoveRight,
    MoveUp,
    MoveDown,
    Confirm,
    Back,
    Menu,
    GlobalMenu,
    PreviousFilter,
    NextFilter,
    Downloads,
    GameDetails,
    ToggleQuickSettings,
    /// <summary>Y: abre a Central de Controle (rede, Wi-Fi, Bluetooth, downloads).</summary>
    Connectivity,
}

public sealed class GamepadPoller
{
    // 0.32 (auditoria): cada aperto de botão na biblioteca ia para o log (746 linhas num dia).
    // Os primeiros bastam para diagnosticar o controle; depois disso, uma linha avisando e silêncio.
    private const int MaxButtonLogLines = 60;
    private static int _buttonLogLines;
    /// <summary>Volta a anotar botões (chamado quando o launcher volta de um jogo ou acorda).</summary>
    public static void ResetButtonLog() => System.Threading.Interlocked.Exchange(ref _buttonLogLines, 0);
    private static void LogButton(string line)
    {
        var n = System.Threading.Interlocked.Increment(ref _buttonLogLines);
        if (n <= MaxButtonLogLines) DebugLog.Write(line);
        else if (n == MaxButtonLogLines + 1) DebugLog.Write($"[GamepadPoller] {MaxButtonLogLines} eventos de botão anotados — os próximos não vão para o log nesta sessão.");
    }

    // === Calibração do analógico ===
    // Precisa passar de PressDeadzone para começar um movimento.
    private const short StickPressDeadzone = 18000;
    // Precisa cair abaixo de ReleaseDeadzone para "soltar" (histerese — evita ruído do stick).
    private const short StickReleaseDeadzone = 8000;

    // === Debounce / cooldown ===
    // Um press só é confirmado depois de ficar pressionado por esse tempo.
    private const int PressDebounceMs = 35;
    // Depois de soltar, espera esse tempo antes de aceitar um novo press (anti-bounce).
    private const int ReleaseCooldownMs = 120;

    // === Repeat ===
    // v0.25.9: mais rápido (antes 500/220 ms). Depois de RepeatFastAfterMs segurando, acelera.
    private const int RepeatInitialDelayMs = 330;
    private const int RepeatIntervalMs = 110;
    private const int RepeatFastAfterMs = 1500;
    private const int RepeatFastIntervalMs = 70;

    private readonly XInput.Buttons[] _previousButtons = new XInput.Buttons[4];

    private readonly DirectionState[] _leftState  = new DirectionState[4];
    private readonly DirectionState[] _rightState = new DirectionState[4];
    private readonly DirectionState[] _upState    = new DirectionState[4];
    private readonly DirectionState[] _downState  = new DirectionState[4];

    private int _activeSlot = -1;
    private DateTime _lastDiag = DateTime.MinValue;
    private DateTime _slotLockedUntil = DateTime.MinValue;

    public bool IsConnected { get; private set; }
    public int ActiveSlot => _activeSlot;

    private struct DirectionState
    {
        public bool IsActive;                    // "held" confirmado
        public DateTime FirstObservedPress;      // quando começou o press atual (para debounce)
        public DateTime HeldSince;               // quando foi confirmado como press
        public DateTime LastRepeat;              // último emit de repeat
        public DateTime ReleasedAt;              // último release confirmado (para cooldown)
    }

    /// <summary>
    /// Magnitude absoluta de um eixo XInput como int.
    /// IMPORTANTE: o cast pra int ANTES do Math.Abs é obrigatório — sThumb* são short e
    /// short.MinValue (-32768) não tem oposto positivo representável em short
    /// (OverflowException "Negating the minimum value of a twos complement number is invalid").
    /// O cast promove pra int, que cabe ±32768 sem estourar.
    /// </summary>
    private static int AbsAxis(short value) => Math.Abs((int)value);

    public IReadOnlyList<GamepadAction> Poll()
    {
        // v0.24.x (Fase 3 Linux): no Linux o gamepad é lido via evdev
        // (/dev/input/event*), o substituto nativo do XInput.
        if (OperatingSystem.IsLinux())
        {
            return PollLinux();
        }

        if (!OperatingSystem.IsWindows()) return Array.Empty<GamepadAction>();

        try
        {
            var actions = new List<GamepadAction>();
            UpdateActiveSlot();

            if ((DateTime.Now - _lastDiag).TotalSeconds >= 60)
            {
                _lastDiag = DateTime.Now;
                var slotInfo = _activeSlot >= 0 ? _activeSlot.ToString() : "none";
                var connected = "";
                for (uint s = 0; s < 4; s++)
                    if (XInput.TryGetState(s, out _)) connected += s;
                DebugLog.Write($"[GamepadPoller] Estado: slot={slotInfo}, conectados=[{connected}], lock={(_slotLockedUntil > DateTime.Now ? "sim" : "não")}");
            }

            if (_activeSlot < 0 || !XInput.TryGetState((uint)_activeSlot, out var state))
            {
                IsConnected = false;
                ResetAllSlots();
                return actions;
            }

            IsConnected = true;
            var buttons = (XInput.Buttons)state.Gamepad.wButtons;
            var prevButtons = _previousButtons[_activeSlot];

            // =========================================================
            // v0.19: OTIMIZAÇÃO DE PERFORMANCE (Early Return)
            // =========================================================
            bool buttonsChanged = buttons != prevButtons;
            // v0.19.1-fix: AbsAxis promove pra int antes do Math.Abs (evita OverflowException em sThumb == short.MinValue).
            bool sticksMoving = AbsAxis(state.Gamepad.sThumbLX) > StickPressDeadzone ||
                                AbsAxis(state.Gamepad.sThumbLY) > StickPressDeadzone ||
                                AbsAxis(state.Gamepad.sThumbRX) > StickPressDeadzone ||
                                AbsAxis(state.Gamepad.sThumbRY) > StickPressDeadzone;

            // Verifica se alguma direção ainda está "engajada" e precisa ser solta
            bool anyDirectionActive = _leftState[_activeSlot].IsActive ||
                                      _rightState[_activeSlot].IsActive ||
                                      _upState[_activeSlot].IsActive ||
                                      _downState[_activeSlot].IsActive;

            // Se nada mudou, os analógicos estão parados E nenhuma direção está travada...
            if (!buttonsChanged && !sticksMoving && !anyDirectionActive)
            {
                return actions; // Pula todo o processamento pesado
            }
            // =========================================================
            // FIM DA OTIMIZAÇÃO
            // =========================================================

            // Botões de face
            if (WasJustPressed(buttons, prevButtons, XInput.Buttons.Start))          actions.Add(GamepadAction.GlobalMenu);
            if (WasJustPressed(buttons, prevButtons, XInput.Buttons.Back))           actions.Add(GamepadAction.Menu);
            if (WasJustPressed(buttons, prevButtons, XInput.Buttons.A))              actions.Add(GamepadAction.Confirm);
            if (WasJustPressed(buttons, prevButtons, XInput.Buttons.B))              actions.Add(GamepadAction.Back);
            if (WasJustPressed(buttons, prevButtons, XInput.Buttons.LeftShoulder))   actions.Add(GamepadAction.PreviousFilter);
            if (WasJustPressed(buttons, prevButtons, XInput.Buttons.RightShoulder))  actions.Add(GamepadAction.NextFilter);
            if (WasJustPressed(buttons, prevButtons, XInput.Buttons.Y))              actions.Add(GamepadAction.Connectivity);
            if (WasJustPressed(buttons, prevButtons, XInput.Buttons.X))              actions.Add(GamepadAction.GameDetails);

            // === Direcionais ===
            var lx = state.Gamepad.sThumbLX;
            var ly = state.Gamepad.sThumbLY;

            bool dpadLeft  = buttons.HasFlag(XInput.Buttons.DPadLeft);
            bool dpadRight = buttons.HasFlag(XInput.Buttons.DPadRight);
            bool dpadUp    = buttons.HasFlag(XInput.Buttons.DPadUp);
            bool dpadDown  = buttons.HasFlag(XInput.Buttons.DPadDown);

            // PRIORIDADE: se qualquer D-Pad estiver pressionado, o analógico é ignorado em AMBOS os eixos.
            // Isso evita o bug "MoveLeft + MoveDown" causado por deriva do stick enquanto o D-Pad é usado.
            bool anyDpadPressed = dpadLeft || dpadRight || dpadUp || dpadDown;

            int slot = _activeSlot;
            var now = DateTime.UtcNow;

            // LEFT
            bool leftRaw = anyDpadPressed
                ? dpadLeft
                : (_leftState[slot].IsActive ? lx < -StickReleaseDeadzone : lx < -StickPressDeadzone);
            if (ProcessDirection(ref _leftState[slot], leftRaw, now, slot, "Left"))
                actions.Add(GamepadAction.MoveLeft);

            // RIGHT
            bool rightRaw = anyDpadPressed
                ? dpadRight
                : (_rightState[slot].IsActive ? lx > StickReleaseDeadzone : lx > StickPressDeadzone);
            if (ProcessDirection(ref _rightState[slot], rightRaw, now, slot, "Right"))
                actions.Add(GamepadAction.MoveRight);

            // UP
            bool upRaw = anyDpadPressed
                ? dpadUp
                : (_upState[slot].IsActive ? ly > StickReleaseDeadzone : ly > StickPressDeadzone);
            if (ProcessDirection(ref _upState[slot], upRaw, now, slot, "Up"))
                actions.Add(GamepadAction.MoveUp);

            // DOWN
            bool downRaw = anyDpadPressed
                ? dpadDown
                : (_downState[slot].IsActive ? ly < -StickReleaseDeadzone : ly < -StickPressDeadzone);
            if (ProcessDirection(ref _downState[slot], downRaw, now, slot, "Down"))
                actions.Add(GamepadAction.MoveDown);

            if (actions.Count > 0)
                LogButton($"[GamepadPoller] Ações slot {slot}: {string.Join(", ", actions)}");

            return actions;
        }
        catch (Exception ex)
        {
            DebugLog.Write($"[GamepadPoller] EXCEPTION em Poll: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}");
            return Array.Empty<GamepadAction>();
        }
        finally
        {
            for (uint slot = 0; slot < 4; slot++)
            {
                if (XInput.TryGetState(slot, out var s))
                    _previousButtons[slot] = (XInput.Buttons)s.Gamepad.wButtons;
                else
                    _previousButtons[slot] = default;
            }
        }
    }

    /// <summary>
    /// Aplica debounce + cooldown + repeat em uma direção.
    /// Retorna true quando o consumidor deve emitir a ação de movimento.
    /// </summary>
    private bool ProcessDirection(ref DirectionState state, bool rawPressed, DateTime now, int slot, string name)
    {
        if (!rawPressed)
        {
            state.FirstObservedPress = DateTime.MinValue;

            if (state.IsActive)
            {
                state.IsActive = false;
                state.HeldSince = DateTime.MinValue;
                state.LastRepeat = DateTime.MinValue;
                state.ReleasedAt = now;
                LogButton($"[GamepadPoller] RELEASE {name} slot={slot}");
            }
            return false;
        }

        // rawPressed = true
        if (state.IsActive)
        {
            // Já confirmado como "held" — só checa timing de repeat
            if ((now - state.HeldSince).TotalMilliseconds < RepeatInitialDelayMs)
                return false;

            var heldMs = (now - state.HeldSince).TotalMilliseconds;
            if ((now - state.LastRepeat).TotalMilliseconds < (heldMs >= RepeatFastAfterMs ? RepeatFastIntervalMs : RepeatIntervalMs))
                return false;

            state.LastRepeat = now;
            DebugLog.Write($"[GamepadPoller] REPEAT  {name} slot={slot}");
            return true;
        }

        // Ainda não é "held" — debounce
        if (state.FirstObservedPress == DateTime.MinValue)
            state.FirstObservedPress = now;

        if ((now - state.FirstObservedPress).TotalMilliseconds < PressDebounceMs)
            return false;

        // Cooldown pós-release (anti-bounce do D-Pad / glitch do stick)
        if (state.ReleasedAt != DateTime.MinValue &&
            (now - state.ReleasedAt).TotalMilliseconds < ReleaseCooldownMs)
        {
            return false;
        }

        // Press confirmado
        state.IsActive = true;
        state.HeldSince = now;
        state.LastRepeat = now;
        state.FirstObservedPress = DateTime.MinValue;
        state.ReleasedAt = DateTime.MinValue;
        LogButton($"[GamepadPoller] PRESS   {name} slot={slot}");
        return true;
    }

    private void UpdateActiveSlot()
    {
        for (uint slot = 0; slot < 4; slot++)
        {
            if (!XInput.TryGetState(slot, out var s))
            {
                _previousButtons[slot] = default;
                continue;
            }

            var cur = (XInput.Buttons)s.Gamepad.wButtons;
            var prev = _previousButtons[slot];

            bool isButtonPressed = (cur & ~prev) != 0;
            bool isStickMoving =
                Math.Abs((int)s.Gamepad.sThumbLX) > StickPressDeadzone ||
                Math.Abs((int)s.Gamepad.sThumbLY) > StickPressDeadzone ||
                Math.Abs((int)s.Gamepad.sThumbRX) > StickPressDeadzone ||
                Math.Abs((int)s.Gamepad.sThumbRY) > StickPressDeadzone;

            if (isButtonPressed || isStickMoving)
            {
                if ((int)slot != _activeSlot)
                {
                    DebugLog.Write($"[GamepadPoller] Slot → {slot} (input detectado)");
                    _activeSlot = (int)slot;
                }
                _slotLockedUntil = DateTime.Now.AddSeconds(3);
                return;
            }
        }

        if (_activeSlot >= 0 && XInput.TryGetState((uint)_activeSlot, out _))
            return;

        for (uint slot = 0; slot < 4; slot++)
        {
            if (XInput.TryGetState(slot, out _))
            {
                if ((int)slot != _activeSlot)
                    DebugLog.Write($"[GamepadPoller] Slot → {slot} (fallback)");
                _activeSlot = (int)slot;
                return;
            }
        }
        _activeSlot = -1;
    }

    private void ResetAllSlots()
    {
        for (var i = 0; i < 4; i++)
        {
            _previousButtons[i] = default;
            _leftState[i]  = default;
            _rightState[i] = default;
            _upState[i]    = default;
            _downState[i]  = default;
        }
    }

    private static bool WasJustPressed(XInput.Buttons current, XInput.Buttons previous, XInput.Buttons button)
        => current.HasFlag(button) && !previous.HasFlag(button);

    // ---------------------- Linux (evdev) ----------------------

    private readonly EvdevGamepadReader? _evdev = OperatingSystem.IsLinux() ? new EvdevGamepadReader() : null;
    private HashSet<ushort> _prevDown = new();
    private bool _wantExclusive;

    /// <summary>
    /// Linux: pede o controle só para o launcher (QS aberto) ou devolve ao jogo. Só é aplicado
    /// com todos os botões soltos — assim o jogo não fica com L3/R3 "presos" nem recebe o B que fecha o QS.
    /// </summary>
    public void SetExclusive(bool on)
    {
        _wantExclusive = on;
        // Ao desligar, solta já (sem esperar o próximo poll, que pode não vir se o timer parar).
        // Soltar o grab com botão pressionado é inofensivo; o ioctl só retira o acesso exclusivo.
        if (!on && _evdev is { Grabbed: true }) _evdev.SetGrab(false);
    }
    private int _prevHatX;
    private int _prevHatY;

    private IReadOnlyList<GamepadAction> PollLinux()
    {
        var actions = new List<GamepadAction>();
        if (_evdev is null) return actions;

        _evdev.Poll();
        IsConnected = _evdev.IsConnected;
        var down = new HashSet<ushort>(_evdev.DownButtons);
        if (_evdev.Grabbed != _wantExclusive && down.Count == 0) _evdev.SetGrab(_wantExclusive);

        // Edge detection: só emite na transição solto → pressionado.
        // (repeat automático do D-pad e sticks analógicos ficam para depois do
        // primeiro teste no Bazzite)
        Emit(down, actions, EvdevGamepadReader.BtnSouth, GamepadAction.Confirm);
        Emit(down, actions, EvdevGamepadReader.BtnEast, GamepadAction.Back);
        // xpad: Xbox Y = 0x134 ("BTN_Y"), Xbox X = 0x133 ("BTN_X") — nomes legados do kernel;
        // outros drivers usam a posição. LinuxSwapXY (settings.json) inverte.
        _linuxSwapXY ??= HandheldLauncher.Core.Services.AppSettingsStore.Load().LinuxSwapXY;
        var yCode = _linuxSwapXY == true ? EvdevGamepadReader.BtnNorth : EvdevGamepadReader.BtnWest;
        var xCode = _linuxSwapXY == true ? EvdevGamepadReader.BtnWest : EvdevGamepadReader.BtnNorth;
        Emit(down, actions, yCode, GamepadAction.Connectivity);
        // Igual ao Windows: Start (☰) = menu global, Select/View = Menu.
        Emit(down, actions, EvdevGamepadReader.BtnStart, GamepadAction.GlobalMenu);
        Emit(down, actions, EvdevGamepadReader.BtnSelect, GamepadAction.Menu);
        Emit(down, actions, xCode, GamepadAction.GameDetails);
        Emit(down, actions, EvdevGamepadReader.BtnTl, GamepadAction.PreviousFilter);
        Emit(down, actions, EvdevGamepadReader.BtnTr, GamepadAction.NextFilter);

        // D-pad: ABS_HAT (eixos) ou botões dedicados (alguns pads emitem só um).
        if (JustDown(down, EvdevGamepadReader.BtnDpadUp) || (_evdev.HatY == -1 && _prevHatY != -1)) actions.Add(GamepadAction.MoveUp);
        if (JustDown(down, EvdevGamepadReader.BtnDpadDown) || (_evdev.HatY == 1 && _prevHatY != 1)) actions.Add(GamepadAction.MoveDown);
        if (JustDown(down, EvdevGamepadReader.BtnDpadLeft) || (_evdev.HatX == -1 && _prevHatX != -1)) actions.Add(GamepadAction.MoveLeft);
        if (JustDown(down, EvdevGamepadReader.BtnDpadRight) || (_evdev.HatX == 1 && _prevHatX != 1)) actions.Add(GamepadAction.MoveRight);

        // Analógico esquerdo: direção com repeat (400 ms inicial, depois 120 ms).
        int sx = _evdev.StickX > 0.5 ? 1 : _evdev.StickX < -0.5 ? -1 : 0;
        int sy = _evdev.StickY > 0.5 ? 1 : _evdev.StickY < -0.5 ? -1 : 0;
        var dirKey = sx * 3 + sy;
        var now = DateTime.UtcNow;
        if (dirKey == 0) _linuxStickDir = 0;
        else if (dirKey != _linuxStickDir) { _linuxStickDir = dirKey; _linuxStickNext = now.AddMilliseconds(RepeatInitialDelayMs); AddStick(actions, sx, sy); }
        else if (now >= _linuxStickNext) { _linuxStickNext = now.AddMilliseconds(RepeatIntervalMs); AddStick(actions, sx, sy); }

        // D-pad: repeat ao segurar (a primeira ação já saiu pela borda acima), com aceleração.
        int dx = _evdev.HatX != 0 ? _evdev.HatX : down.Contains(EvdevGamepadReader.BtnDpadRight) ? 1 : down.Contains(EvdevGamepadReader.BtnDpadLeft) ? -1 : 0;
        int dy = _evdev.HatY != 0 ? _evdev.HatY : down.Contains(EvdevGamepadReader.BtnDpadDown) ? 1 : down.Contains(EvdevGamepadReader.BtnDpadUp) ? -1 : 0;
        var dKey = dx * 3 + dy;
        if (dKey == 0) _linuxDpadDir = 0;
        else if (dKey != _linuxDpadDir)
        {
            _linuxDpadDir = dKey;
            _linuxDpadHeldSince = now;
            _linuxDpadNext = now.AddMilliseconds(RepeatInitialDelayMs);
        }
        else if (now >= _linuxDpadNext)
        {
            var fast = (now - _linuxDpadHeldSince).TotalMilliseconds >= RepeatFastAfterMs;
            _linuxDpadNext = now.AddMilliseconds(fast ? RepeatFastIntervalMs : RepeatIntervalMs);
            AddStick(actions, dx, dy);
        }

        // Combo L3+R3 abre o Quick Settings (equivalente ao GameInputHelper do Windows).
        if (down.Contains(EvdevGamepadReader.BtnThumbl) && down.Contains(EvdevGamepadReader.BtnThumbr)
            && (!_prevDown.Contains(EvdevGamepadReader.BtnThumbl) || !_prevDown.Contains(EvdevGamepadReader.BtnThumbr)))
        {
            actions.Add(GamepadAction.ToggleQuickSettings);
        }

        _prevDown = down;
        _prevHatX = _evdev.HatX;
        _prevHatY = _evdev.HatY;
        return actions;
    }

    private bool? _linuxSwapXY;
    private int _linuxStickDir;
    private DateTime _linuxStickNext;
    private int _linuxDpadDir;
    private DateTime _linuxDpadHeldSince;
    private DateTime _linuxDpadNext;

    private static void AddStick(List<GamepadAction> actions, int sx, int sy)
    {
        if (Math.Abs(sx) >= Math.Abs(sy) && sx != 0) actions.Add(sx < 0 ? GamepadAction.MoveLeft : GamepadAction.MoveRight);
        else if (sy != 0) actions.Add(sy < 0 ? GamepadAction.MoveUp : GamepadAction.MoveDown);
    }

    private void Emit(HashSet<ushort> down, List<GamepadAction> actions, ushort code, GamepadAction action)
    {
        if (JustDown(down, code)) actions.Add(action);
    }

    private bool JustDown(HashSet<ushort> down, ushort code)
        => down.Contains(code) && !_prevDown.Contains(code);
}