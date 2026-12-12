namespace HandheldLauncher.Core.Models;

public class AppSettings
{
    public bool HwInfoDisabled { get; set; }

    // v0.28 (bateria): o HWiNFO fica lendo sensores sem parar. Só é aberto com o HUD ligado
    // (é dele que vêm os watts de CPU/GPU do HUD) e fechado 1 min depois do HUD desligar —
    // só se foi o launcher que abriu. false = comportamento antigo (sempre aberto).
    public bool HwInfoOnlyWithHud { get; set; } = true;

    // v0.28 (bateria): leitor extra do controle durante o jogo que só anota no log o que vê
    // (diagnóstico do L3+R3, não abre nada). Desligado por padrão; ligar só para investigar.
    public bool LogXInputDuringGame { get; set; }

    // v0.28 (pedido do usuário: tirar a dependência do RTSS): quem desenha o HUD.
    // "auto" = o launcher desenha (janela por cima do jogo, FPS medido pelo launcher); jogo em
    // tela cheia exclusiva usa o RTSS, se estiver instalado. "launcher" = sempre o launcher.
    // "rtss" = como antes (só o RTSS).
    public string HudRenderer { get; set; } = "auto";
      // 🟢 NOVO: Substitui o FreezeGameOnOverlay e o GameModeEnabled
    public bool IsolateControllerOnOverlay { get; set; } = true;

    // 0.27 beta.72 (17/11): no Legion Go 2 o controle às vezes liga "mudo" (aparece no Windows,
    // mas não manda botão) até o Legion Space abrir. Não há como saber de fora se está mudo ou
    // só parado.
    // 18/11: o jeito principal passou a ser mandar ao controle, ao abrir o launcher e ao acordar
    // da suspensão, o pedido HID "liga a saída XInput", sem abrir janela nenhuma. Hipótese: é o
    // que o Legion Space faz ao abrir (o teste no aparelho confirma). Só age com o Legion Space
    // fechado e sem jogo aberto.
    public bool WakeControllerWithHidCommand { get; set; } = true;

    // Plano B (desligado por padrão desde 18/11): abrir o Legion Space ao iniciar, minimizar a
    // janela dele e voltar para a frente. Fica no settings.json para o caso de o pedido HID não
    // bastar. Chave nova de propósito: o build de teste anterior gravava
    // "WakeControllerWithLegionSpaceAtStartup": true, e as duas coisas juntas confundiriam o teste.
    public bool OpenLegionSpaceAtStartup { get; set; } = false;

    // 18/11: na tela da senha do Windows o launcher ainda não está aberto, então o pedido HID
    // acima não ajuda ali. Com isto ligado, o launcher registra uma tarefa do Windows que roda na
    // INICIALIZAÇÃO (antes do login) só para mandar aquele pedido ao controle.
    public bool WakeControllerAtBoot { get; set; } = true;

    // 22/11: qual controle decide os watts no TDP inteligente. "v2" (padrão): regra única "watt a
    // mais só se comprar FPS", validado no banco fixo de cenários. "v1": o das betas 66–73, mantido
    // como reserva caso o v2 se comporte mal em algum jogo.
    public string SmartTdpEngine { get; set; } = "v2";

    // 22/11: com o Auto ligado, trava o FPS do jogo na meta pelo RTSS (perfil do executável do
    // jogo; o valor que o jogo tinha antes é devolvido ao fechar). Sem quadros além da meta, a placa
    // de vídeo não gasta à toa e o TDP desce mais. Desligado por padrão (decisão do usuário, 18/11).
    public bool SmartTdpLimitFps { get; set; } = false;

    // 22/11: medição de FPS própria (eventos de quadro do Windows, como o PresentMon), usada pelo
    // TDP inteligente quando o RTSS não mede o jogo. Só fica ligada durante uma sessão do Auto.
    public bool OwnFpsMeter { get; set; } = true;

    // 18/11 (instalação limpa do usuário): o TDP não funcionou porque o driver do PawnIO não foi
    // instalado. Com isto ligado, o launcher confere ao abrir e instala sozinho os componentes que
    // vêm no pacote (PawnIO e HidHide). O RTSS nunca é instalado sem o usuário pedir.
    public bool AutoInstallComponents { get; set; } = true;

    // Versão do launcher em que o aviso de componentes em falta já foi mostrado (para não repetir
    // o aviso toda abertura).
    public string? ComponentsNoticeShownFor { get; set; }

    // v0.25.9: o reinício do controle (pnputil /restart-device) ao fechar o
    // Quick Settings veio na 0.25.3 para jogos que não voltam a abrir o
    // controle (Days Gone). Desde a 0.25.7 o launcher abre sempre como
    // administrador, então ele passou a rodar em TODO fechamento — e no
    // Legion Go 2 re-enumerar o controle é o que às vezes o faz sumir.
    // Ligado por padrão (mantém o comportamento atual); desligar serve para
    // testar se o controle travado vem daqui. Sem opção visível desde a
    // limpeza do menu (11/11); só pelo settings.json.
    public bool RestartControllerAfterOverlay { get; set; } = true;

    // v0.25.9: o QS pega o foco ao abrir com jogo rodando. O Windows não
    // entrega XInput a quem está em segundo plano, então o jogo para de
    // receber o controle enquanto o painel está aberto (testado no Legion Go 2,
    // 11/11). Em tela cheia o Windows mostra o fundo preto do sistema atrás do
    // painel — aceito pelo usuário. Sem opção visível; fica aqui como saída de
    // emergência (settings.json). Chave nova de propósito: quem testou o
    // experimento antigo (FocusOverlayOnOpen=false gravado) recebe o padrão.
    public bool OverlayTakesFocus { get; set; } = true;

    // Linux: alguns drivers de controle Xbox usam X/Y "por posição" e outros "por nome".
    // Sem interface (só settings.json): true troca X e Y no Linux.
    public bool LinuxSwapXY { get; set; } = false;

    /// <summary>
    /// Linux (experimental, settings.json): abre o Quick Settings como janela "filha" do jogo,
    /// sem tirar o foco dele — evita o jogo minimizar/tela preta. Ligado por padrão desde
    /// o teste de 12/11 (GNOME/X11: jogo fica FOCUSED com o QS aberto). Só tem efeito no Linux.
    /// </summary>
    public bool LinuxQsSemFoco { get; set; } = true;

    // v0.24.1: caminho de recurso, DESLIGADO por padrão. Medido no driver
    // HidHide 1.5.230: as escritas passam sem administrador, por isso não é
    // preciso UAC nenhum para mascarar o controle. Se uma versão futura do
    // driver recusar, ligar isto delega o mascaramento ao processo elevado
    // ("--elevated-task hidhide-hide/restore") — ao custo de um UAC por
    // abertura/fecho do overlay. Desligado, o estado apenas fica no log e na
    // Saúde do aparelho.
    public bool HidHideElevateOnDemand { get; set; } = false;

    /// <summary>
    /// 0.31 (ajudante privilegiado, docs/admin-helper.md etapa 2): com o launcher ainda como
    /// administrador, TDP, ventoinha e temperatura passam pelo processo ajudante (com o caminho
    /// antigo de reserva). Ligado nas betas para validar no aparelho; settings.json desliga.
    /// </summary>
    public bool UsePrivilegedHelper { get; set; } = true;
   public bool GameModeEnabled { get; set; } = true;
    public string RawgApiKey { get; set; } = string.Empty;
    public int Theme { get; set; } = 0;
    public int LayoutTheme { get; set; } = 0;

    // v0.25.2: versão do tema Cartoon (falso = escuro/roxo, verdadeiro = claro/papel).
    // Só vale com LayoutTheme == 3; o resto da paleta continua bloqueado.
    public bool CartoonLightMode { get; set; }
    public int UiFont { get; set; } = 0;
    public int UiFontSize { get; set; } = 14;
    public int TileSize { get; set; } = 1;
    public bool VerticalLayout { get; set; } = false;
    public bool Animations { get; set; } = true;

    // v0.28 (bateria): fora da tomada as animações são desligadas sozinhas (voltam na tomada).
    public bool ReduceAnimationsOnBattery { get; set; } = true;

    /// <summary>
    /// v0.28: com um jogo aberto, avisa na tela quando o carregador desconecta (e quando volta).
    /// Caso real: o cabo soltou no meio do FC 27 a 35 W e a bateria foi de 67% a 33% em 23 min
    /// sem o usuário perceber.
    /// </summary>
    public bool AlertChargerDuringGame { get; set; } = true;

    /// <summary>0.30: tira o Lossless Scaling da inicialização do Windows (o launcher o abre só quando escolhido).</summary>
    public bool BlockLosslessAutostart { get; set; } = true;
    /// <summary>0.31: estilo do Quick Settings — 0 Abas (padrão), 1 Lista (tudo numa coluna), 2 Resumo (números ao vivo + seções).</summary>
    public int QsStyle { get; set; } = 0;

    /// <summary>0.31: o assistente de primeira execução já foi concluído (ou pulado).</summary>
    public bool FirstRunDone { get; set; }
    public bool SoundEffects { get; set; } = true;
    public int SoundTheme { get; set; } = 0;
    public int SoundVolume { get; set; } = 50;
    public string SteamGridDbApiKey { get; set; } = string.Empty;
    public string SteamWebApiKey { get; set; } = string.Empty;
    public string SteamId64 { get; set; } = string.Empty;
    public string? IgdbClientId { get; set; }
    public bool SyncthingEnabled { get; set; } = false;
    public string? IgdbClientSecret { get; set; }
    public List<string> XboxScanFolders { get; set; } = new();
    public string EdenExecutablePath { get; set; } = string.Empty;
    public List<string> EdenRomFolders { get; set; } = new();

    // Ports (24/11): pastas-raiz com uma subpasta por jogo (ver PortsLibraryScanner). Vazio =
    // procura sozinho em \Ports, \Emuladores\Ports etc. de cada disco.
    public List<string> PortsFolders { get; set; } = new();
    // v0.16.2: padrão Handheld (tela cheia) — pedido do usuário. Só vale
    // pra quem ainda não tem essa chave salva (instalação nova); quem já
    // escolheu Desktop/Handheld mantém a escolha. AutoRestart continua
    // false: a reabertura automática (tarefa agendada) só é criada quando
    // o usuário salva o modo Handheld nas Configurações, então uma
    // instalação nova abre em tela cheia sem ficar presa num loop de
    // reabertura. O InstallTask.ps1 do instalador já fazia o mesmo.
    public bool KioskMode { get; set; } = true;
    public bool AutoRestart { get; set; } = false;
    public bool ModeChosen { get; set; } = false;
    public int ColorMode { get; set; } = 0;
    // v0.26: o HUD do Quick Settings começa no preset que o usuário deixou;
    // sem histórico (instalação nova) começa no "Completo".
    public int OverlayPreset { get; set; } = 0;
    public bool OverlayPresetChosen { get; set; }

    // v0.16: opt-in pro canal beta do Velopack. Default false — ninguém sai
    // do canal estável sem pedir. Ver UpdateService.
    public bool BetaChannelOptIn { get; set; } = false;

    // v0.16: opt-in pra suspender (congelar) o processo do jogo enquanto o
    // Quick Settings está aberto. Default false — alguns anti-cheats (EAC,
    // BattlEye, Vanguard) podem marcar NtSuspendProcess como suspeito. Ver
    // InputBlockService.BlockGamepadForGame / OverlayWindow.
    public bool FreezeGameOnOverlay { get; set; } = false;

    // v0.16.4: o Quick Settings pega o foco enquanto está aberto, então o jogo
    // para de receber os botões (a maioria dos jogos ignora o controle sem
    // foco). Desligado por padrão: alguns jogos em tela cheia exclusiva
    // minimizam ao perder o foco — testar jogo por jogo.
    public bool FocusOverlayInGame { get; set; } = false;

    // TDP e outros
    public string TdpMode { get; set; } = "Normal";
    /// <summary>v0.18.5: último valor do TDP personalizado (W), lembrado mesmo depois de voltar pra um perfil.</summary>
    public int TdpCustomWatts { get; set; } = 20;
    /// <summary>v0.27: TDP inteligente — ajusta os watts sozinho pela meta de FPS e lembra o valor de cada jogo.</summary>
    public bool SmartTdpEnabled { get; set; } = false;
    /// <summary>v0.27: meta de FPS do TDP inteligente.</summary>
    public int SmartTdpTargetFps { get; set; } = 60;
    public string FanMode { get; set; } = "Automático";
    public int Volume { get; set; } = 70;
    public int Brightness { get; set; } = 80;

    // Atalhos de Teclado
    public string KeyPrevFilter { get; set; } = "Q";
    public string KeyNextFilter { get; set; } = "E";
    public string KeyDownloads { get; set; } = "D";
    public string KeyContextMenu { get; set; } = "Space";
    public string KeyGlobalMenu { get; set; } = "Escape";
    public string KeyCloseGame { get; set; } = "Ctrl+W";
    public string KeyLaunchGame { get; set; } = "Enter";

    // 🦆 Lossless Scaling (Patinho)
    public string LosslessScalingPath { get; set; } = string.Empty;
    public int LosslessMultiplier { get; set; } = 2; // Padrão: 2x
}