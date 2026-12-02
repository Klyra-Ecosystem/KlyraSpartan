using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Windows.Globalization;
using Windows.Storage;
using Windows.System.UserProfile;

namespace Klyra_Remastered.Services
{
    /// <summary>
    /// Reactive multi-language service for Klyra Spartan supporting:
    ///   - "system": Automatic Windows language detection (pt-* -> pt-BR, es-* -> es-ES, others -> en-US)
    ///   - "pt-BR": Português (Brasil)
    ///   - "en-US": English (Global fallback)
    ///   - "es-ES": Español
    /// </summary>
    public sealed class LocalizationService
    {
        public static LocalizationService Instance { get; } = new LocalizationService();

        public const string PrefSystem = "system";
        public const string LangPtBr = "pt-BR";
        public const string LangEnUs = "en-US";
        public const string LangEsEs = "es-ES";
        private const string LocalSettingsKey = "AppLanguage";

        private readonly Dictionary<string, string> _ptBr;
        private readonly Dictionary<string, string> _enUs;
        private readonly Dictionary<string, string> _esEs;

        public string SelectedPreference { get; private set; } = PrefSystem;
        public string CurrentLanguage { get; private set; } = LangEnUs;
        public CultureInfo CurrentCulture { get; private set; } = CultureInfo.GetCultureInfo(LangEnUs);

        public event EventHandler LanguageChanged;

        private LocalizationService()
        {
            _ptBr = BuildPtBrDictionary();
            _enUs = BuildEnUsDictionary();
            _esEs = BuildEsEsDictionary();

            string savedPref = ReadSavedLocalPreference();
            ApplyLanguagePreference(savedPref, notify: false);
        }

        private static string ReadSavedLocalPreference()
        {
            try
            {
                var values = ApplicationData.Current.LocalSettings?.Values;
                if (values != null && values.TryGetValue(LocalSettingsKey, out object raw) && raw is string s && !string.IsNullOrWhiteSpace(s))
                {
                    return NormalizePreferenceCode(s);
                }
            }
            catch { }
            return PrefSystem;
        }

        public static string NormalizePreferenceCode(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return PrefSystem;
            string t = raw.Trim();
            if (t.Equals(PrefSystem, StringComparison.OrdinalIgnoreCase) || t.Equals("auto", StringComparison.OrdinalIgnoreCase))
                return PrefSystem;
            if (t.StartsWith("pt", StringComparison.OrdinalIgnoreCase))
                return LangPtBr;
            if (t.StartsWith("es", StringComparison.OrdinalIgnoreCase))
                return LangEsEs;
            if (t.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                return LangEnUs;
            return PrefSystem;
        }

        public static string DetectWindowsLanguageWithFallback()
        {
            string primaryTag = null;
            try
            {
                primaryTag = GlobalizationPreferences.Languages?.FirstOrDefault();
            }
            catch { }

            if (string.IsNullOrWhiteSpace(primaryTag))
            {
                try
                {
                    primaryTag = CultureInfo.InstalledUICulture?.Name ?? CultureInfo.CurrentUICulture?.Name;
                }
                catch { }
            }

            if (!string.IsNullOrWhiteSpace(primaryTag))
            {
                if (primaryTag.StartsWith("pt", StringComparison.OrdinalIgnoreCase))
                    return LangPtBr;
                if (primaryTag.StartsWith("es", StringComparison.OrdinalIgnoreCase))
                    return LangEsEs;
            }

            // Global fallback for English and any non-PT/ES OS language (French, German, Japanese, etc.)
            return LangEnUs;
        }

        public void ApplyLanguagePreference(string preference, bool notify = true)
        {
            string normalizedPref = NormalizePreferenceCode(preference);
            string resolvedLang = normalizedPref == PrefSystem
                ? DetectWindowsLanguageWithFallback()
                : normalizedPref;

            bool changed = !string.Equals(SelectedPreference, normalizedPref, StringComparison.OrdinalIgnoreCase) ||
                           !string.Equals(CurrentLanguage, resolvedLang, StringComparison.OrdinalIgnoreCase);

            SelectedPreference = normalizedPref;
            CurrentLanguage = resolvedLang;

            try
            {
                CurrentCulture = CultureInfo.GetCultureInfo(resolvedLang);
            }
            catch
            {
                CurrentCulture = CultureInfo.InvariantCulture;
            }

            try
            {
                var values = ApplicationData.Current.LocalSettings?.Values;
                if (values != null)
                {
                    values[LocalSettingsKey] = normalizedPref;
                }
            }
            catch { }

            try
            {
                ApplicationLanguages.PrimaryLanguageOverride = normalizedPref == PrefSystem
                    ? string.Empty
                    : resolvedLang;
            }
            catch { }

            try
            {
                Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "--lang=" + resolvedLang);
            }
            catch { }

            if (notify && changed)
            {
                LanguageChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public void ForceBroadcastLanguageChanged()
        {
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }

        public string BuildAcceptLanguageHeader()
        {
            if (string.Equals(CurrentLanguage, LangPtBr, StringComparison.OrdinalIgnoreCase))
                return "pt-BR,pt;q=0.9,en-US;q=0.7,en;q=0.5";
            if (string.Equals(CurrentLanguage, LangEsEs, StringComparison.OrdinalIgnoreCase))
                return "es-ES,es;q=0.9,en-US;q=0.7,en;q=0.5";
            return "en-US,en;q=0.9";
        }

        public string Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;

            Dictionary<string, string> active = _enUs;
            if (CurrentLanguage == LangPtBr) active = _ptBr;
            else if (CurrentLanguage == LangEsEs) active = _esEs;

            if (active.TryGetValue(key, out string val))
                return val;
            if (_enUs.TryGetValue(key, out string fallback))
                return fallback;
            if (_ptBr.TryGetValue(key, out string ptFallback))
                return ptFallback;

            return key;
        }

        public string Format(string key, params object[] args)
        {
            string pattern = Get(key);
            if (args == null || args.Length == 0) return pattern;
            try
            {
                return string.Format(CurrentCulture, pattern, args);
            }
            catch
            {
                return pattern;
            }
        }

        public string FormatRelativeTime(DateTimeOffset timestampUtc)
        {
            TimeSpan diff = DateTimeOffset.UtcNow - timestampUtc;
            if (diff.TotalMinutes < 1)
                return Get("Time_JustNow");
            if (diff.TotalMinutes < 60)
            {
                int m = Math.Max(1, (int)diff.TotalMinutes);
                return m == 1 ? Get("Time_1MinAgo") : Format("Time_NMinAgo", m);
            }
            if (diff.TotalHours < 24)
            {
                int h = Math.Max(1, (int)diff.TotalHours);
                return h == 1 ? Get("Time_1HourAgo") : Format("Time_NHoursAgo", h);
            }
            DateTime localDate = timestampUtc.LocalDateTime.Date;
            DateTime today = DateTime.Now.Date;
            if (localDate == today.AddDays(-1))
                return Get("Time_Yesterday");
            if (diff.TotalDays < 7)
                return Format("Time_NDaysAgo", (int)diff.TotalDays);
            return timestampUtc.LocalDateTime.ToString("g", CurrentCulture);
        }

        public bool IsDefaultNewTabTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return true;
            return string.Equals(title, "Nova guia", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(title, "New tab", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(title, "Nueva pestaña", StringComparison.OrdinalIgnoreCase);
        }

        // =====================================================================
        // PORTUGUÊS (BRASIL) — pt-BR
        // =====================================================================
        private static Dictionary<string, string> BuildPtBrDictionary()
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                // General & Relative Time
                ["Common_Save"] = "Salvar",
                ["Common_Cancel"] = "Cancelar",
                ["Common_Close"] = "Fechar",
                ["Common_Back"] = "Voltar",
                ["Common_Remove"] = "Remover",
                ["Common_Add"] = "Adicionar",
                ["Common_Yes"] = "Sim",
                ["Common_No"] = "Não",
                ["Common_OK"] = "OK",
                ["Common_On"] = "Ativado",
                ["Common_Off"] = "Desativado",
                ["Common_Loading"] = "Carregando...",
                ["Time_JustNow"] = "agora mesmo",
                ["Time_1MinAgo"] = "há 1 minuto",
                ["Time_NMinAgo"] = "há {0} minutos",
                ["Time_1HourAgo"] = "há 1 hora",
                ["Time_NHoursAgo"] = "há {0} horas",
                ["Time_Yesterday"] = "ontem",
                ["Time_NDaysAgo"] = "há {0} dias",

                // Tabs, Titlebar & Hover Memory Card
                ["Tab_NewTab"] = "Nova guia",
                ["Tab_NewTabTooltip"] = "Nova guia (Ctrl+T)",
                ["Tab_CloseTooltip"] = "Fechar guia (Ctrl+W)",
                ["Tab_ScrollLeftTooltip"] = "Rolar guias para a esquerda",
                ["Tab_ScrollRightTooltip"] = "Rolar guias para a direita",
                ["Tab_ShowSetAsideTooltip"] = "Guias que você separou",
                ["Tab_SweepTabsTooltip"] = "Separar estas guias",
                ["Tab_RecentlyClosedTooltip"] = "Guias fechadas recentemente (Ctrl+Shift+T)",
                ["Tab_RecentlyClosedHeader"] = "Guias fechadas recentemente",
                ["Tab_RecentlyClosedEmpty"] = "Nenhuma guia fechada recentemente",
                ["Tab_ClearList"] = "Limpar lista",
                ["Tab_Ctx_NewTab"] = "Nova guia",
                ["Tab_Ctx_ReopenClosed"] = "Reabrir guia fechada",
                ["Tab_Ctx_Duplicate"] = "Duplicar",
                ["Tab_Ctx_PinUnpin"] = "Fixar / Desafixar guia",
                ["Tab_Ctx_RefreshAll"] = "Atualizar tudo",
                ["Tab_Ctx_FavoriteAll"] = "Adicionar guias aos favoritos",
                ["Tab_Ctx_CloseTab"] = "Fechar guia",
                ["Tab_Ctx_CloseOthers"] = "Fechar outras guias",
                ["Tab_Ctx_CloseRight"] = "Fechar guias à direita",
                ["Tab_Hover_NewTabSub"] = "Página de nova guia",
                ["Tab_Hover_InPrivateNewTabSub"] = "Navegação InPrivate • Nova guia",
                ["Tab_Hover_ReadingMode"] = "Modo de Leitura",
                ["Tab_Hover_ReadingModeDomain"] = "Modo de Leitura • {0}",
                ["Tab_Hover_MemoryUsage"] = "Uso de memória: {0} MB",
                ["Window_CaptionOneMore"] = "{0} e mais 1 página",
                ["Window_CaptionManyMore"] = "{0} e mais {1} páginas",

                // Toolbar, Address Bar & Security Flyout
                ["Nav_BackTooltip"] = "Voltar (Alt+Seta para a Esquerda)",
                ["Nav_ForwardTooltip"] = "Avançar (Alt+Seta para a Direita)",
                ["Nav_RefreshTooltip"] = "Atualizar (F5)",
                ["Nav_StopTooltip"] = "Parar carregamento (Esc)",
                ["Nav_HomeTooltip"] = "Página Inicial",
                ["Addr_Placeholder"] = "Pesquisar ou inserir endereço da Web",
                ["Addr_RecentSearch"] = "Pesquisa recente",
                ["Ssl_ButtonTooltip"] = "Exibir informações do site",
                ["Ssl_HeaderDefault"] = "Informações de segurança",
                ["Ssl_SearchOrAddress"] = "Pesquisar na Web ou inserir endereço",
                ["Ssl_ReadingActive"] = "Modo de Leitura ativo",
                ["Ssl_HttpsSecure"] = "Conexão criptografada segura (SSL/TLS) com {0}.",
                ["Ssl_HttpUnencrypted"] = "A conexão com este site não é criptografada (HTTP). Tenha cuidado ao inserir dados sensíveis.",
                ["Ssl_InternalPage"] = "Página interna do navegador.",
                ["Toolbar_ReadingViewTooltip"] = "Modo de leitura (Ctrl+Shift+R)",
                ["Toolbar_StarTooltip"] = "Adicionar aos favoritos ou à lista de leitura (Ctrl+D)",
                ["Toolbar_HubTooltip"] = "Hub (Favoritos, lista de leitura, histórico e downloads)",
                ["Toolbar_WebNotesTooltip"] = "Adicionar anotações",
                ["Toolbar_ShareTooltip"] = "Compartilhar",
                ["Toolbar_AccountTooltip"] = "Klyra Account e sincronização",
                ["Toolbar_SignInTooltip"] = "Entrar na Klyra Account",
                ["Toolbar_MoreTooltip"] = "Configurações e mais (Alt+X)",

                // Star Flyout & Favorites Bar
                ["FavFlyout_Favorites"] = "Favoritos",
                ["FavFlyout_ReadingList"] = "Lista de leitura",
                ["FavFlyout_NameHeader"] = "Nome",
                ["FavFlyout_SaveInHeader"] = "Salvar em",
                ["FavFlyout_FolderFavorites"] = "Favoritos",
                ["FavFlyout_FolderBar"] = "Barra de Favoritos",
                ["FavFlyout_FolderWork"] = "Trabalho e Estudo",
                ["FavFlyout_ShowOnBar"] = "Mostrar na Barra de Favoritos",
                ["FavBar_EmptyHint"] = "Adicione sites à Barra de Favoritos usando o ícone ☆ na barra de endereços.",

                // '...' More Menu
                ["Menu_NewTab"] = "Nova guia",
                ["Menu_NewWindow"] = "Nova janela",
                ["Menu_NewInPrivate"] = "Nova janela InPrivate",
                ["Menu_Zoom"] = "Zoom",
                ["Menu_ZoomOutTooltip"] = "Reduzir zoom",
                ["Menu_ZoomResetTooltip"] = "Redefinir zoom (100%)",
                ["Menu_ZoomInTooltip"] = "Ampliar zoom",
                ["Menu_FullScreenTooltip"] = "Tela inteira (F11)",
                ["Menu_Favorites"] = "Favoritos",
                ["Menu_History"] = "Histórico",
                ["Menu_FindOnPage"] = "Localizar na página",
                ["Menu_Print"] = "Imprimir",
                ["Menu_PinToStart"] = "Fixar esta página no Iniciar",
                ["Menu_Downloads"] = "Downloads",
                ["Menu_Settings"] = "Configurações",

                // Contextual Bars (Reading View & Find on Page)
                ["ReadingBar_Title"] = "Modo de Leitura",
                ["ReadingBar_ThemeLabel"] = "Tema da página:",
                ["ReadingBar_Light"] = "Claro",
                ["ReadingBar_Paper"] = "Papel",
                ["ReadingBar_Dark"] = "Escuro",
                ["ReadingBar_TextSize"] = "Texto:",
                ["ReadingBar_Exit"] = "Sair do modo de leitura",
                ["FindBar_Placeholder"] = "Localizar na página",
                ["FindBar_PrevTooltip"] = "Anterior (Shift+Enter)",
                ["FindBar_NextTooltip"] = "Próximo (Enter)",
                ["FindBar_CloseTooltip"] = "Fechar barra de pesquisa (Esc)",
                ["FindBar_MatchFound"] = "Correspondência localizada",
                ["FindBar_NoMatches"] = "Sem resultados",

                // Bottom Notification Bars (Permissions, Autofill, Downloads)
                ["Perm_DefaultPrompt"] = "Deseja permitir que este site acesse este recurso?",
                ["Perm_FormatPrompt"] = "Deseja permitir que {0} {1}?",
                ["Perm_Camera"] = "use sua câmera",
                ["Perm_Mic"] = "use seu microfone",
                ["Perm_Location"] = "acesse sua localização",
                ["Perm_Notifications"] = "exiba notificações",
                ["Perm_Clipboard"] = "leia sua área de transferência",
                ["Perm_MultiDownloads"] = "baixe vários arquivos automaticamente",
                ["Perm_Files"] = "acesse arquivos locais selecionados",
                ["Perm_Generic"] = "use a permissão '{0}'",
                ["Autofill_PromptDefault"] = "Deseja salvar estas entradas de formulário para preenchimento automático?",
                ["Autofill_PromptFormat"] = "Deseja salvar '{0}' nas entradas de preenchimento automático do Klyra Spartan?",
                ["Autofill_NotNow"] = "Agora não",
                ["Autofill_SavedToast"] = "Informações salvas no preenchimento automático.",
                ["Autofill_SavedEntryFallback"] = "Entrada salva",
                ["Autofill_SecondaryFallback"] = "Preenchimento automático",
                ["Dl_AskDangerous"] = "O que deseja fazer com {0}? Este tipo de arquivo pode danificar seu dispositivo.",
                ["Dl_AskNormal"] = "O que deseja fazer com {0}{1} de {2}?",
                ["Dl_ProgressKnown"] = "Baixando {0}... {1:F0}% ({2} de {3})",
                ["Dl_ProgressUnknown"] = "Baixando {0}... ({1})",
                ["Dl_Completed"] = "Download de {0} concluído.",
                ["Dl_Interrupted"] = "O download de {0} foi interrompido{1}",
                ["Dl_Run"] = "Executar",
                ["Dl_Save"] = "Salvar",
                ["Dl_SaveAs"] = "Salvar como",
                ["Dl_Resume"] = "Retomar",
                ["Dl_Retry"] = "Tentar novamente",
                ["Dl_Open"] = "Abrir",
                ["Dl_OpenFile"] = "Abrir arquivo",
                ["Dl_OpenFolder"] = "Abrir pasta",
                ["Dl_ViewDownloads"] = "Exibir downloads",
                ["Dl_DismissTooltip"] = "Fechar barra de download",
                ["Dl_Status_AwaitingSize"] = "Aguardando confirmação • {0} • {1}",
                ["Dl_Status_Awaiting"] = "Aguardando confirmação • {0}",
                ["Dl_Status_DownloadingPct"] = "Baixando ({0:F0}%) • {1} de {2}",
                ["Dl_Status_Downloading"] = "Baixando • {0}",
                ["Dl_Status_Completed"] = "Baixado • {0} • {1}",
                ["Dl_Status_Cancelled"] = "Cancelado",
                ["Dl_Status_InterruptedReason"] = "Interrompido • {0}",
                ["Dl_Status_Interrupted"] = "Interrompido",
                ["Dl_Err_AccessDenied"] = "Sem permissão para gravar no destino",
                ["Dl_Err_NoSpace"] = "Espaço em disco insuficiente",
                ["Dl_Err_NameTooLong"] = "Nome de arquivo muito longo",
                ["Dl_Err_TooLarge"] = "Arquivo muito grande para o sistema de arquivos",
                ["Dl_Err_Blocked"] = "Bloqueado pela verificação de segurança do sistema",
                ["Dl_Err_NetFailed"] = "Falha na conexão de rede",
                ["Dl_Err_NetTimeout"] = "Tempo limite de rede esgotado",
                ["Dl_Err_NetDisconnected"] = "Rede desconectada",
                ["Dl_Err_ServerDown"] = "Servidor indisponível",
                ["Dl_Err_ServerError"] = "Erro retornado pelo servidor",
                ["Dl_Err_ServerForbidden"] = "Acesso negado pelo servidor",
                ["Dl_FileTypeChoice"] = "Arquivo ({0})",

                // Toasts & General Messages
                ["Toast_WebViewInitWarn"] = "Aviso ao inicializar WebView2: {0}",
                ["Toast_SelectDownloadsFolder"] = "Selecione sua pasta Downloads para permitir a abertura no Explorador de Arquivos.",
                ["Toast_SavedInDownloadsRun"] = "Arquivo salvo em Downloads ({0}). Execute-o pela pasta aberta.",
                ["Toast_CannotpickDest"] = "Não foi possível selecionar o destino: {0}",
                ["Toast_NoClosedTabs"] = "Nenhuma guia fechada recentemente.",
                ["Toast_TabsFavorited"] = "{0} guia(s) adicionada(s) aos favoritos.",
                ["Toast_OpenSiteBeforeSetAside"] = "Abra pelo menos um site antes de separar suas guias.",
                ["Toast_TabsSetAside"] = "{0} guia(s) separada(s). Clique em 'Guias que você separou' para restaurá-las.",
                ["Toast_ReadingViewFailed"] = "Não foi possível abrir esta página no modo de leitura.",
                ["Toast_AddedReadingList"] = "Adicionado à Lista de Leitura no Hub.",
                ["Toast_AddedFavorites"] = "Página salva nos Favoritos.",
                ["Toast_OpenWebForNotes"] = "Abra uma página da Web para adicionar anotações.",
                ["Toast_NotesCaptureFailed"] = "Não foi possível capturar a página para Anotações da Web.",
                ["Toast_OpenWebForShare"] = "Abra uma página da Web para compartilhar.",
                ["Share_Description"] = "Compartilhado via Klyra Spartan",
                ["Toast_OpenWebForPrint"] = "Abra uma página da Web antes de imprimir.",
                ["Toast_OpenWebForPin"] = "Abra uma página da Web para fixá-la no Menu Iniciar.",
                ["Toast_PinnedToStart"] = "Página fixada no Menu Iniciar!",
                ["Toast_PinToStartFailed"] = "Não foi possível fixar esta página no Iniciar.",
                ["Toast_BrowsingDataCleared"] = "Dados de navegação selecionados foram limpos.",
                ["Toast_SessionExpired"] = "Sua sessão da Klyra Account expirou. Faça login novamente.",
                ["Toast_UpdatingAvatar"] = "Atualizando foto de perfil...",
                ["Toast_AvatarUpdated"] = "Foto de perfil atualizada com sucesso!",
                ["Toast_SignedOut"] = "Você saiu da sua Klyra Account.",
                ["Toast_ConnectedAs"] = "Conectado como {0}. Klyra Sync ativo.",
                ["Toast_2FaEnabled"] = "Verificação em duas etapas (2FA) ativada com sucesso!",

                // Account Toolbar Flyout & App Updates
                ["AccFlyout_SignOutTitle"] = "Sincronizar o Klyra Spartan",
                ["AccFlyout_SignOutDesc"] = "Entre para manter seus favoritos, guias separadas, histórico e preenchimento automático sincronizados.",
                ["AccFlyout_SignInBtn"] = "Entrar com Klyra Account",
                ["AccFlyout_CreateBtn"] = "Criar conta",
                ["AccFlyout_ChangeAvatarTooltip"] = "Alterar foto de perfil",
                ["AccFlyout_SyncNow"] = "Sincronizar agora",
                ["AccFlyout_AccountSettings"] = "Configurações da conta",
                ["AccFlyout_CheckUpdates"] = "Verificar se há atualizações do aplicativo",
                ["AccFlyout_SignOut"] = "Sair",

                // App Update Service & Dialog
                ["Update_CheckingToast"] = "Verificando se há atualizações do Klyra Spartan...",
                ["Update_AlreadyUpToDateTitle"] = "Klyra Spartan",
                ["Update_AlreadyUpToDateBody"] = "O Klyra Spartan já está atualizado (versão {0}).",
                ["Update_CheckFailedBody"] = "Não foi possível verificar atualizações no momento. Verifique sua conexão com a internet.",
                ["Update_HeaderBrand"] = "Atualização do Klyra Spartan",
                ["Update_DialogTitle"] = "Achamos uma nova atualização do navegador.",
                ["Update_VersionTransition"] = "Vai da versão {0} para {1}",
                ["Update_BodyReason"] = "Atualizar é importante para corrigir bugs e melhorias no navegador.",
                ["Update_PrimaryBtn"] = "Baixar e instalar agora",
                ["Update_SecondaryBtn"] = "Lembrar-me mais tarde",
                ["Update_DownloadingPct"] = "Baixando pacote de atualização... {0:F0}% ({1} de {2})",
                ["Update_DownloadingIndet"] = "Baixando pacote de atualização... ({0})",
                ["Update_CancelDownload"] = "Cancelar download",
                ["Update_LaunchingInstaller"] = "Iniciando o instalador nativo do Windows...",
                ["Update_ExeSavedReady"] = "Instalador salvo em Downloads ({0}). Clique abaixo para executá-lo.",
                ["Update_OpenDownloadsBtn"] = "Abrir pasta Downloads",
                ["Update_OpenReleasePageBtn"] = "Abrir página da versão",
                ["Update_DownloadError"] = "Falha ao baixar a atualização: {0}",

                // Hub Pane
                ["Hub_Favorites"] = "Favoritos",
                ["Hub_ReadingList"] = "Lista de leitura",
                ["Hub_History"] = "Histórico",
                ["Hub_Downloads"] = "Downloads",
                ["Hub_PinTooltip"] = "Fixar painel",
                ["Hub_CloseTooltip"] = "Fechar Hub",
                ["Hub_ImportHtml"] = "Importar HTML",
                ["Hub_ExportHtml"] = "Exportar HTML",
                ["Hub_SearchFavorites"] = "Pesquisar nos favoritos",
                ["Hub_FavoritesEmpty"] = "Selecione ☆ na barra de endereços para salvar seus sites favoritos aqui.",
                ["Hub_DeleteFavoriteTooltip"] = "Excluir favorito",
                ["Hub_ReadingListEmpty"] = "Clique na estrela ☆ na barra de endereços e escolha Lista de Leitura para salvar artigos para ler depois.",
                ["Hub_RemoveReadingTooltip"] = "Remover da lista de leitura",
                ["Hub_ClearAllHistory"] = "Limpar todo o histórico",
                ["Hub_SearchHistory"] = "Pesquisar no histórico",
                ["Hub_HistoryEmpty"] = "Seu histórico de navegação aparecerá aqui.",
                ["Hub_Hist_LastHour"] = "Última hora",
                ["Hub_Hist_EarlierToday"] = "Hoje mais cedo",
                ["Hub_Hist_Yesterday"] = "Ontem",
                ["Hub_Hist_LastWeek"] = "Semana passada",
                ["Hub_Hist_Older"] = "Mais antigos",
                ["Hub_ClearAllDownloads"] = "Limpar tudo",
                ["Hub_DownloadsEmpty"] = "Os arquivos baixados da Web aparecerão aqui.",
                ["Hub_ImportedSuccess"] = "{0} favorito(s) importado(s) com sucesso.",
                ["Hub_ImportError"] = "Não foi possível importar o arquivo de favoritos.",
                ["Hub_ExportSuccess"] = "Favoritos exportados com sucesso!",
                ["Hub_ExportError"] = "Não foi possível exportar os favoritos.",
                ["Hub_HistoryCleared"] = "Histórico de navegação limpo.",
                ["Hub_CannotOpenFile"] = "Não foi possível abrir o arquivo diretamente.",
                ["Hub_HtmlDoc"] = "Documento HTML",

                // New Tab View
                ["Ntp_CustomizeTooltip"] = "Personalizar esta página",
                ["Ntp_CustomizeHeader"] = "Personalizar Nova Guia",
                ["Ntp_ShowTopSites"] = "Mostrar Principais Sites",
                ["Ntp_BlankPage"] = "Página em branco",
                ["Ntp_AddSiteBtn"] = "+ Adicionar um site",
                ["Ntp_AddSiteLink"] = "Adicionar um site",
                ["Ntp_ResetDefaultSites"] = "Restaurar sites padrão",
                ["Ntp_InPrivateTitle"] = "Navegando InPrivate",
                ["Ntp_InPrivateDesc"] = "Quando você usa abas InPrivate, seus dados de navegação (como histórico, arquivos temporários de internet e guias separadas) não são salvos neste computador após fechar a janela.",
                ["Ntp_SearchPlaceholder"] = "Pesquisar na Web ou digitar endereço",
                ["Ntp_SearchTooltip"] = "Pesquisar",
                ["Ntp_TopSitesHeader"] = "Principais sites",
                ["Ntp_PinSiteTooltip"] = "Fixar este site",
                ["Ntp_UnpinSiteTooltip"] = "Desafixar este site",
                ["Ntp_EditSite"] = "Editar site",
                ["Ntp_SiteTitleHeader"] = "Título",
                ["Ntp_SiteTitlePlaceholder"] = "Ex.: Wikipédia",
                ["Ntp_SiteUrlHeader"] = "Endereço Web (URL)",
                ["Ntp_PinCheckBox"] = "Fixar nos Principais Sites",

                // Set Aside Panel
                ["SetAside_Header"] = "Guias que você separou",
                ["SetAside_EmptyTitle"] = "Separe suas guias",
                ["SetAside_EmptyDesc"] = "Clique no botão 'Separar estas guias' no canto superior esquerdo para guardar suas abas abertas e retomá-las mais tarde exatamente de onde parou.",
                ["SetAside_OneTab"] = "1 guia",
                ["SetAside_ManyTabs"] = "{0} guias",
                ["SetAside_RestoreTabs"] = "Restaurar guias",
                ["SetAside_MoreActions"] = "Mais ações",
                ["SetAside_RemoveGroup"] = "Remover grupo",
                ["SetAside_RemoveSingleTab"] = "Remover guia",
                ["SetAside_FavoritedToast"] = "Guias adicionadas aos favoritos na pasta '{0}'.",
                ["SetAside_FolderPrefix"] = "Guias de {0}",

                // Error Page Overlay
                ["Err_BlockedTitle"] = "Hmm, não conseguimos abrir este endereço interno",
                ["Err_BlockedTabTitle"] = "Endereço bloqueado",
                ["Err_BlockedSub"] = "Páginas internas exclusivas de outros navegadores foram desativadas para manter sua experiência nativa no Klyra Spartan.",
                ["Err_BlockedBullet"] = "• Utilize o Hub e o menu Configurações (...) na barra superior do Klyra Spartan.",
                ["Err_BlockedTech"] = "O protocolo solicitado não é suportado neste navegador.",
                ["Err_CodePrefix"] = "Código de erro: {0}",
                ["Err_OfflineTitle"] = "Você não está conectado",
                ["Err_OfflineSub"] = "E a Web simplesmente não é a mesma sem você.",
                ["Err_OfflineTry"] = "Vamos conectar você novamente",
                ["Err_OfflineCables"] = "• Verifique se os cabos de rede estão conectados.",
                ["Err_OfflineAirplane"] = "• Certifique-se de que você não está no modo avião e veja se o Wi-Fi está ligado.",
                ["Err_OfflineRouter"] = "• Reinicie seu roteador.",
                ["Err_OfflineTech"] = "Sem conexão ativa com a Internet no momento.",
                ["Err_CertTitle"] = "Este site não é seguro",
                ["Err_CertSub"] = "Isso pode significar que alguém está tentando enganar você ou interceptar informações enviadas ao servidor. Recomendamos cuidado ao acessar este endereço.",
                ["Err_CertClockBullet"] = "• Verifique se a data e a hora do seu computador estão corretas.",
                ["Err_CertExpired"] = "O certificado de segurança deste site expirou ou ainda não é válido.",
                ["Err_CertNameMismatch"] = "O nome do host no certificado de segurança difere do endereço que você está tentando visitar.",
                ["Err_CertRevoked"] = "O certificado de segurança deste site foi revogado.",
                ["Err_CertUntrusted"] = "O computador não confia no certificado de segurança apresentado por este site.",
                ["Err_ReachTitle"] = "Hmm, não conseguimos alcançar esta página",
                ["Err_ReachTabTitle"] = "Não é possível alcançar esta página",
                ["Err_TryThis"] = "Tente isto",
                ["Err_CheckNetBullet"] = "• Verifique sua conexão de rede.",
                ["Err_CheckUrlPrefix"] = "• Certifique-se de que o endereço web está correto: ",
                ["Err_SearchWebFormat"] = "Pesquisar \"{0}\" na Web",
                ["Err_RefreshBtn"] = "Atualizar a página",
                ["Err_NetSettingsBtn"] = "Configurações de rede",
                ["Err_Details"] = "Detalhes",
                ["Err_FailedAccessFormat"] = "Falha ao acessar {0}",
                ["Err_DnsNotResolved"] = "Não foi possível localizar o endereço DNS deste site.",
                ["Err_Timeout"] = "O site demorou muito para responder.",
                ["Err_ConnReset"] = "A conexão com o site foi redefinida.",
                ["Err_ConnRefused"] = "O servidor recusou a conexão ou está inacessível no momento.",
                ["Err_TooManyRedirects"] = "Houve redirecionamentos em excesso ao tentar abrir esta página.",
                ["Err_GenericFail"] = "Não foi possível concluir a conexão com esta página da Web.",

                // Web Notes Overlay & Browser Popup Window
                ["Notes_PenTooltip"] = "Caneta esferográfica",
                ["Notes_HighlighterTooltip"] = "Marca-texto",
                ["Notes_EraserTooltip"] = "Borracha",
                ["Notes_TypedNoteTooltip"] = "Adicionar uma nota digitada",
                ["Notes_ColorRed"] = "Vermelho",
                ["Notes_ColorYellow"] = "Amarelo",
                ["Notes_ColorBlue"] = "Azul",
                ["Notes_ColorGreen"] = "Verde",
                ["Notes_ColorBlack"] = "Preto",
                ["Notes_ClearInk"] = "Limpar traços",
                ["Notes_SaveTooltip"] = "Salvar imagem da anotação",
                ["Notes_ExitTooltip"] = "Sair das anotações da Web",
                ["Notes_Exit"] = "Sair",
                ["Notes_NoteHeader"] = "Nota {0}",
                ["Notes_NotePlaceholder"] = "Digite uma nota...",
                ["Notes_PngImage"] = "Imagem PNG",
                ["Notes_SavedSuccess"] = "Anotação da Web salva com sucesso!",
                ["Notes_SaveError"] = "Não foi possível salvar a anotação.",
                ["Popup_OpenInTabTooltip"] = "Abrir em uma nova guia",
                ["Popup_CloseTooltip"] = "Fechar janela",
                ["Popup_ResizeTooltip"] = "Redimensionar janela",

                // Native WebView2 Context Menu & JS/Auth Dialogs
                ["WvCtx_OpenLinkNewTab"] = "Abrir link em nova guia",
                ["WvCtx_OpenLinkNewWin"] = "Abrir link em nova janela",
                ["WvCtx_CopyLink"] = "Copiar link",
                ["WvCtx_OpenImgNewTab"] = "Abrir imagem em nova guia",
                ["WvCtx_SaveImgAs"] = "Salvar imagem como",
                ["WvCtx_CopyImg"] = "Copiar imagem",
                ["WvCtx_CopyImgLink"] = "Copiar link da imagem",
                ["WvCtx_Cut"] = "Recortar",
                ["WvCtx_Copy"] = "Copiar",
                ["WvCtx_Paste"] = "Colar",
                ["WvCtx_SelectAll"] = "Selecionar tudo",
                ["WvCtx_Inspect"] = "Inspecionar elemento",
                ["WvDlg_ThisPage"] = "Esta página",
                ["WvDlg_BeforeUnloadBody"] = "As alterações feitas podem não ser salvas se você sair desta página.",
                ["WvDlg_Says"] = "{0} diz",
                ["WvDlg_Asks"] = "{0} pergunta",
                ["WvDlg_Prompts"] = "{0} solicita informações",
                ["WvDlg_LeaveTitle"] = "Sair desta página?",
                ["WvDlg_LeaveBtn"] = "Sair",
                ["WvDlg_StayBtn"] = "Permanecer",
                ["WvDlg_AuthUserHeader"] = "Nome de usuário",
                ["WvDlg_AuthUserPlaceholder"] = "Usuário",
                ["WvDlg_AuthPassHeader"] = "Senha",
                ["WvDlg_AuthServerPrompt"] = "O servidor {0} exige nome de usuário e senha.",
                ["WvDlg_AuthTitle"] = "Segurança do Klyra Spartan",
                ["WvDlg_SignInBtn"] = "Entrar",

                // Settings Pane
                ["Set_Header"] = "Configurações",
                ["Set_CloseTooltip"] = "Fechar configurações",
                ["Set_AccSection"] = "Conta e sincronização",
                ["Set_AccSignedOutDesc"] = "Entre com sua Klyra Account para sincronizar favoritos, guias separadas, histórico, preenchimento automático e configurações.",
                ["Set_SignInBtn"] = "Entrar",
                ["Set_CreateAccBtn"] = "Criar conta",
                ["Set_ChangePhotoLink"] = "Alterar foto",
                ["Set_RemovePhotoLink"] = "Remover foto",
                ["Set_SyncMasterHeader"] = "Sincronizar favoritos, guias separadas e configurações",
                ["Set_SyncHistHeader"] = "Sincronizar histórico e preenchimento automático",
                ["Set_RecoveryEmailLabel"] = "E-mail de recuperação",
                ["Set_NoneConfigured"] = "Nenhum configurado",
                ["Set_ChangeLink"] = "Alterar",
                ["Set_NewRecoveryHeader"] = "Novo e-mail de recuperação",
                ["Set_CurrentPwdRequired"] = "Senha atual (obrigatória)",
                ["Set_CurrentPwdPlaceholder"] = "Digite sua senha atual",
                ["Set_2FaHeader"] = "Verificação em duas etapas (2FA) por e-mail",
                ["Set_2FaEnablePrompt"] = "Confirme sua senha atual para enviar o código de ativação do 2FA:",
                ["Set_2FaDisablePrompt"] = "Confirme sua senha atual para desativar a verificação em duas etapas:",
                ["Set_ConfirmBtn"] = "Confirmar",
                ["Set_ManagePortal"] = "Gerenciar no Portal Web",
                ["Set_ClearCloudBtn"] = "Limpar dados da nuvem",
                ["Set_DeleteAccBtn"] = "Excluir conta",
                ["Set_ClearCloudWarn"] = "Esta ação apagará permanentemente seus favoritos, guias separadas, configurações, histórico e preenchimentos automáticos salvos no Klyra Sync (seus dados locais serão mantidos). Não pode ser desfeita.",
                ["Set_TypeYesClearHeader"] = "Digite \"yes\" para confirmar a limpeza da nuvem:",
                ["Set_ConfirmClearCloudBtn"] = "Limpar nuvem",
                ["Set_DeleteAccWarn"] = "Tem certeza? Esta ação exclui permanentemente sua Klyra Account, sessões e todos os dados sincronizados na nuvem. Não pode ser desfeita.",
                ["Set_TypeYesDeleteHeader"] = "Digite \"yes\" para confirmar a exclusão permanente:",
                ["Set_ConfirmDeleteBtn"] = "Excluir permanentemente",
                ["Set_LanguageHeader"] = "Idioma",
                ["Set_Lang_System"] = "Padrão do Windows (Automático)",
                ["Set_Lang_PtBr"] = "Português (Brasil)",
                ["Set_Lang_EnUs"] = "English",
                ["Set_Lang_EsEs"] = "Español",
                ["Set_ThemeHeader"] = "Escolher um tema",
                ["Set_ThemeLight"] = "Claro",
                ["Set_ThemeDark"] = "Escuro",
                ["Set_OpenWithHeader"] = "Abrir o Klyra Spartan com",
                ["Set_OpenNewTab"] = "Página de nova guia",
                ["Set_OpenHomePage"] = "Página inicial",
                ["Set_ShowHomeToggle"] = "Mostrar o botão Página Inicial",
                ["Set_ShowFavBarToggle"] = "Mostrar a barra de favoritos",
                ["Set_AutofillSection"] = "Preenchimento automático (Formulários)",
                ["Set_AutofillToggle"] = "Salvar e sugerir entradas de formulários",
                ["Set_ManageAutofillBtn"] = "Gerenciar entradas salvas",
                ["Set_AddProfileLink"] = "+ Adicionar perfil",
                ["Set_DeleteAllLink"] = "Apagar todos",
                ["Set_AfName"] = "Nome completo",
                ["Set_AfEmail"] = "E-mail",
                ["Set_AfPhone"] = "Telefone",
                ["Set_AfAddress"] = "Endereço",
                ["Set_AfPostal"] = "CEP",
                ["Set_AfEmpty"] = "Nenhuma informação de formulário salva.",
                ["Set_SearchEngineHeader"] = "Pesquisar na barra de endereços com",
                ["Set_BingDefault"] = "Bing (padrão)",
                ["Set_ClearDataSection"] = "Limpar dados de navegação",
                ["Set_ChooseWhatToClear"] = "Escolher o que limpar",
                ["Set_ChkHistory"] = "Histórico de navegação",
                ["Set_ChkCookies"] = "Cookies e dados de sites salvos",
                ["Set_ChkCache"] = "Dados e arquivos em cache",
                ["Set_ChkDownloads"] = "Histórico de downloads",
                ["Set_ChkSetAside"] = "Guias que separei",
                ["Set_ChkAutofill"] = "Dados de formulários (Autofill)",
                ["Set_ClearBtn"] = "Limpar",
                ["Set_AllClean"] = "Tudo limpo!",
                ["Set_AboutHeader"] = "Sobre este aplicativo",
                ["Set_AboutDesc"] = "Interface inspirada no Microsoft Edge Legacy (1709–20H2) sobre motor Microsoft Edge WebView2 • Integrado ao Klyra Account & Sync.",
                ["Set_UploadingAvatar"] = "Enviando foto de perfil...",
                ["Set_AvatarUpdated"] = "Foto de perfil atualizada!",
                ["Set_AvatarRemoved"] = "Foto de perfil removida.",
                ["Set_EnterPwdRecovery"] = "Informe sua senha atual para atualizar o e-mail de recuperação.",
                ["Set_RecoveryUpdated"] = "E-mail de recuperação atualizado com sucesso.",
                ["Set_EnterPwdConfirm"] = "Digite sua senha atual para confirmar.",
                ["Set_2FaEnabledMsg"] = "Verificação em duas etapas ativada.",
                ["Set_2FaDisabledMsg"] = "Verificação em duas etapas desativada.",
                ["Set_TypeYesCloudErr"] = "Digite exatamente \"yes\" para confirmar a limpeza dos dados na nuvem.",
                ["Set_TypeYesDeleteErr"] = "Digite exatamente \"yes\" para confirmar a exclusão permanente da conta.",
                ["Set_AccDeletedMsg"] = "Conta excluída permanentemente.",

                // Sync Status & Account Dialog
                ["Sync_NotConnected"] = "Não conectado",
                ["Sync_Paused"] = "Sincronização pausada",
                ["Sync_Syncing"] = "Sincronizando...",
                ["Sync_SyncedAt"] = "Sincronizado às {0}",
                ["Sync_Active"] = "Sincronização ativa",
                ["Sync_Failed"] = "Falha ao sincronizar",
                ["Sync_CloudCleared"] = "Dados sincronizados na nuvem apagados com sucesso.",
                ["AccDlg_SignInTitle"] = "Entrar",
                ["AccDlg_SignInSub"] = "Sincronize seus favoritos, guias separadas e configurações.",
                ["AccDlg_EmailHeader"] = "E-mail",
                ["AccDlg_PasswordHeader"] = "Senha",
                ["AccDlg_PasswordPlaceholder"] = "Digite sua senha",
                ["AccDlg_ForgotPwdLink"] = "Esqueceu sua senha?",
                ["AccDlg_NoAccount"] = "Não tem uma conta?",
                ["AccDlg_CreateOne"] = "Crie uma!",
                ["AccDlg_RegisterTitle"] = "Criar conta",
                ["AccDlg_RegisterSub"] = "Crie sua Klyra Account gratuita para usar o Klyra Sync.",
                ["AccDlg_DisplayNameHeader"] = "Nome de exibição",
                ["AccDlg_PrimaryEmailHeader"] = "E-mail principal",
                ["AccDlg_CreateStrongPwd"] = "Crie uma senha forte",
                ["AccDlg_RecoveryOptHeader"] = "E-mail de recuperação (opcional)",
                ["AccDlg_AgreeDocs"] = "Ao criar uma conta, você concorda com nossos documentos:",
                ["AccDlg_PrivacyPolicy"] = "Política de Privacidade",
                ["AccDlg_TermsOfUse"] = "Termos de Uso",
                ["AccDlg_AlreadyHaveAcc"] = "Já tem uma conta? Entrar",
                ["AccDlg_VerifyEmailTitle"] = "Confirme seu e-mail",
                ["AccDlg_VerifyEmailSent"] = "Enviamos um código numérico de 6 dígitos para {0}. Digite-o abaixo para ativar sua conta (válido por 10 minutos).",
                ["AccDlg_VerifyCodeHeader"] = "Código de verificação (6 dígitos)",
                ["AccDlg_ResendCooldown"] = "Reenviar código ({0}s)",
                ["AccDlg_ResendCode"] = "Reenviar código",
                ["AccDlg_VerifyAndFinish"] = "Verificar e concluir",
                ["AccDlg_2FaTitle"] = "Verificar sua identidade",
                ["AccDlg_2FaSent"] = "Enviamos um código numérico de 6 dígitos para {0}. Digite-o abaixo para entrar.",
                ["AccDlg_2FaEnableSent"] = "Digite o código de 6 dígitos enviado para {0} para concluir a ativação da verificação em duas etapas.",
                ["AccDlg_SecurityCodeHeader"] = "Código de segurança (6 dígitos)",
                ["AccDlg_VerifyBtn"] = "Verificar",
                ["AccDlg_RecoverTitle"] = "Recuperar sua conta",
                ["AccDlg_RecoverSub"] = "Informe o e-mail da sua Klyra Account e escolha onde deseja receber o código de uso único.",
                ["AccDlg_AccountEmailHeader"] = "E-mail da conta",
                ["AccDlg_SendCodeTo"] = "Enviar código para:",
                ["AccDlg_PrimaryEmailRadio"] = "E-mail principal da conta",
                ["AccDlg_RecoveryEmailRadio"] = "E-mail de recuperação cadastrado",
                ["AccDlg_SendCodeBtn"] = "Enviar código",
                ["AccDlg_ResetTitle"] = "Redefinir senha",
                ["AccDlg_ResetSub"] = "Digite o código de 6 dígitos enviado por e-mail e defina sua nova senha.",
                ["AccDlg_NewPwdHeader"] = "Nova senha",
                ["AccDlg_ConfirmPwdHeader"] = "Confirmar nova senha",
                ["AccDlg_ResetSubmitBtn"] = "Redefinir senha",
                ["AccDlg_Err_FillLogin"] = "Preencha seu e-mail e sua senha para entrar.",
                ["AccDlg_Err_FillRegister"] = "Informe seu nome de exibição, e-mail principal e uma senha.",
                ["AccDlg_Err_Enter6Digit"] = "Digite o código numérico de 6 dígitos enviado para seu e-mail.",
                ["AccDlg_Err_PendingExpired"] = "A sessão temporária de verificação expirou. Volte e solicite o cadastro novamente.",
                ["AccDlg_CodeResent"] = "Um novo código de verificação foi enviado para seu e-mail.",
                ["AccDlg_Err_EnterEmail"] = "Digite o e-mail da sua Klyra Account.",
                ["AccDlg_Err_EnterNewPwd"] = "Digite sua nova senha.",
                ["AccDlg_Err_PwdMismatch"] = "A confirmação de senha não coincide com a nova senha.",
                ["AccDlg_PwdResetDoneSuffix"] = " Faça login com sua nova senha.",
                ["Rv_TitleFallback"] = "Modo de Leitura",
                ["Rv_ExtractError"] = "Não foi possível extrair o modo de leitura desta página.",
                ["Rv_RenderError"] = "Não foi possível renderizar o conteúdo simplificado desta página.",
                ["Drop_EmptySelection"] = "Nenhum arquivo legível foi encontrado nos itens arrastados.",
                ["Drop_TooLarge"] = "Os arquivos arrastados excedem o limite máximo de 256 MB por envio.",
                ["Drop_TooManyFiles"] = "Limite de 500 arquivos atingido ao arrastar pastas.",
                ["Drop_Failed"] = "Não foi possível enviar os arquivos arrastados para esta página: {0}"
            };
        }

        // =====================================================================
        // ENGLISH (GLOBAL FALLBACK) — en-US
        // =====================================================================
        private static Dictionary<string, string> BuildEnUsDictionary()
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                // General & Relative Time
                ["Common_Save"] = "Save",
                ["Common_Cancel"] = "Cancel",
                ["Common_Close"] = "Close",
                ["Common_Back"] = "Back",
                ["Common_Remove"] = "Remove",
                ["Common_Add"] = "Add",
                ["Common_Yes"] = "Yes",
                ["Common_No"] = "No",
                ["Common_OK"] = "OK",
                ["Common_On"] = "On",
                ["Common_Off"] = "Off",
                ["Common_Loading"] = "Loading...",
                ["Time_JustNow"] = "just now",
                ["Time_1MinAgo"] = "1 minute ago",
                ["Time_NMinAgo"] = "{0} minutes ago",
                ["Time_1HourAgo"] = "1 hour ago",
                ["Time_NHoursAgo"] = "{0} hours ago",
                ["Time_Yesterday"] = "yesterday",
                ["Time_NDaysAgo"] = "{0} days ago",

                // Tabs, Titlebar & Hover Memory Card
                ["Tab_NewTab"] = "New tab",
                ["Tab_NewTabTooltip"] = "New tab (Ctrl+T)",
                ["Tab_CloseTooltip"] = "Close tab (Ctrl+W)",
                ["Tab_ScrollLeftTooltip"] = "Scroll tabs left",
                ["Tab_ScrollRightTooltip"] = "Scroll tabs right",
                ["Tab_ShowSetAsideTooltip"] = "Tabs you've set aside",
                ["Tab_SweepTabsTooltip"] = "Set these tabs aside",
                ["Tab_RecentlyClosedTooltip"] = "Recently closed tabs (Ctrl+Shift+T)",
                ["Tab_RecentlyClosedHeader"] = "Recently closed tabs",
                ["Tab_RecentlyClosedEmpty"] = "No recently closed tabs",
                ["Tab_ClearList"] = "Clear list",
                ["Tab_Ctx_NewTab"] = "New tab",
                ["Tab_Ctx_ReopenClosed"] = "Reopen closed tab",
                ["Tab_Ctx_Duplicate"] = "Duplicate",
                ["Tab_Ctx_PinUnpin"] = "Pin / Unpin tab",
                ["Tab_Ctx_RefreshAll"] = "Refresh all",
                ["Tab_Ctx_FavoriteAll"] = "Add tabs to favorites",
                ["Tab_Ctx_CloseTab"] = "Close tab",
                ["Tab_Ctx_CloseOthers"] = "Close other tabs",
                ["Tab_Ctx_CloseRight"] = "Close tabs to the right",
                ["Tab_Hover_NewTabSub"] = "New tab page",
                ["Tab_Hover_InPrivateNewTabSub"] = "InPrivate browsing • New tab",
                ["Tab_Hover_ReadingMode"] = "Reading View",
                ["Tab_Hover_ReadingModeDomain"] = "Reading View • {0}",
                ["Tab_Hover_MemoryUsage"] = "Memory usage: {0} MB",
                ["Window_CaptionOneMore"] = "{0} and 1 more page",
                ["Window_CaptionManyMore"] = "{0} and {1} more pages",

                // Toolbar, Address Bar & Security Flyout
                ["Nav_BackTooltip"] = "Back (Alt+Left Arrow)",
                ["Nav_ForwardTooltip"] = "Forward (Alt+Right Arrow)",
                ["Nav_RefreshTooltip"] = "Refresh (F5)",
                ["Nav_StopTooltip"] = "Stop loading (Esc)",
                ["Nav_HomeTooltip"] = "Home",
                ["Addr_Placeholder"] = "Search or enter web address",
                ["Addr_RecentSearch"] = "Recent search",
                ["Ssl_ButtonTooltip"] = "View site information",
                ["Ssl_HeaderDefault"] = "Security information",
                ["Ssl_SearchOrAddress"] = "Search the web or enter address",
                ["Ssl_ReadingActive"] = "Reading View active",
                ["Ssl_HttpsSecure"] = "Secure encrypted connection (SSL/TLS) with {0}.",
                ["Ssl_HttpUnencrypted"] = "Your connection to this site is not encrypted (HTTP). Be careful when entering sensitive data.",
                ["Ssl_InternalPage"] = "Internal browser page.",
                ["Toolbar_ReadingViewTooltip"] = "Reading view (Ctrl+Shift+R)",
                ["Toolbar_StarTooltip"] = "Add to favorites or reading list (Ctrl+D)",
                ["Toolbar_HubTooltip"] = "Hub (Favorites, reading list, history, and downloads)",
                ["Toolbar_WebNotesTooltip"] = "Add notes",
                ["Toolbar_ShareTooltip"] = "Share",
                ["Toolbar_AccountTooltip"] = "Klyra Account and sync",
                ["Toolbar_SignInTooltip"] = "Sign in to Klyra Account",
                ["Toolbar_MoreTooltip"] = "Settings and more (Alt+X)",

                // Star Flyout & Favorites Bar
                ["FavFlyout_Favorites"] = "Favorites",
                ["FavFlyout_ReadingList"] = "Reading list",
                ["FavFlyout_NameHeader"] = "Name",
                ["FavFlyout_SaveInHeader"] = "Save in",
                ["FavFlyout_FolderFavorites"] = "Favorites",
                ["FavFlyout_FolderBar"] = "Favorites Bar",
                ["FavFlyout_FolderWork"] = "Work & Study",
                ["FavFlyout_ShowOnBar"] = "Show on Favorites Bar",
                ["FavBar_EmptyHint"] = "Add sites to the Favorites Bar using the ☆ icon in the address bar.",

                // '...' More Menu
                ["Menu_NewTab"] = "New tab",
                ["Menu_NewWindow"] = "New window",
                ["Menu_NewInPrivate"] = "New InPrivate window",
                ["Menu_Zoom"] = "Zoom",
                ["Menu_ZoomOutTooltip"] = "Zoom out",
                ["Menu_ZoomResetTooltip"] = "Reset zoom (100%)",
                ["Menu_ZoomInTooltip"] = "Zoom in",
                ["Menu_FullScreenTooltip"] = "Full screen (F11)",
                ["Menu_Favorites"] = "Favorites",
                ["Menu_History"] = "History",
                ["Menu_FindOnPage"] = "Find on page",
                ["Menu_Print"] = "Print",
                ["Menu_PinToStart"] = "Pin this page to Start",
                ["Menu_Downloads"] = "Downloads",
                ["Menu_Settings"] = "Settings",

                // Contextual Bars (Reading View & Find on Page)
                ["ReadingBar_Title"] = "Reading View",
                ["ReadingBar_ThemeLabel"] = "Page theme:",
                ["ReadingBar_Light"] = "Light",
                ["ReadingBar_Paper"] = "Paper",
                ["ReadingBar_Dark"] = "Dark",
                ["ReadingBar_TextSize"] = "Text:",
                ["ReadingBar_Exit"] = "Exit reading view",
                ["FindBar_Placeholder"] = "Find on page",
                ["FindBar_PrevTooltip"] = "Previous (Shift+Enter)",
                ["FindBar_NextTooltip"] = "Next (Enter)",
                ["FindBar_CloseTooltip"] = "Close find bar (Esc)",
                ["FindBar_MatchFound"] = "Match found",
                ["FindBar_NoMatches"] = "No results",

                // Bottom Notification Bars (Permissions, Autofill, Downloads)
                ["Perm_DefaultPrompt"] = "Do you want to allow this site to access this resource?",
                ["Perm_FormatPrompt"] = "Do you want to allow {0} to {1}?",
                ["Perm_Camera"] = "use your camera",
                ["Perm_Mic"] = "use your microphone",
                ["Perm_Location"] = "access your location",
                ["Perm_Notifications"] = "show notifications",
                ["Perm_Clipboard"] = "read your clipboard",
                ["Perm_MultiDownloads"] = "download multiple files automatically",
                ["Perm_Files"] = "access selected local files",
                ["Perm_Generic"] = "use permission '{0}'",
                ["Autofill_PromptDefault"] = "Do you want to save these form entries for autofill?",
                ["Autofill_PromptFormat"] = "Do you want to save '{0}' to Klyra Spartan form autofill?",
                ["Autofill_NotNow"] = "Not now",
                ["Autofill_SavedToast"] = "Form info saved to autofill.",
                ["Autofill_SavedEntryFallback"] = "Saved entry",
                ["Autofill_SecondaryFallback"] = "Form autofill",
                ["Dl_AskDangerous"] = "What do you want to do with {0}? This type of file could harm your device.",
                ["Dl_AskNormal"] = "What do you want to do with {0}{1} from {2}?",
                ["Dl_ProgressKnown"] = "Downloading {0}... {1:F0}% ({2} of {3})",
                ["Dl_ProgressUnknown"] = "Downloading {0}... ({1})",
                ["Dl_Completed"] = "{0} finished downloading.",
                ["Dl_Interrupted"] = "Download of {0} was interrupted{1}",
                ["Dl_Run"] = "Run",
                ["Dl_Save"] = "Save",
                ["Dl_SaveAs"] = "Save as",
                ["Dl_Resume"] = "Resume",
                ["Dl_Retry"] = "Retry",
                ["Dl_Open"] = "Open",
                ["Dl_OpenFile"] = "Open file",
                ["Dl_OpenFolder"] = "Open folder",
                ["Dl_ViewDownloads"] = "View downloads",
                ["Dl_DismissTooltip"] = "Close download bar",
                ["Dl_Status_AwaitingSize"] = "Awaiting confirmation • {0} • {1}",
                ["Dl_Status_Awaiting"] = "Awaiting confirmation • {0}",
                ["Dl_Status_DownloadingPct"] = "Downloading ({0:F0}%) • {1} of {2}",
                ["Dl_Status_Downloading"] = "Downloading • {0}",
                ["Dl_Status_Completed"] = "Downloaded • {0} • {1}",
                ["Dl_Status_Cancelled"] = "Canceled",
                ["Dl_Status_InterruptedReason"] = "Interrupted • {0}",
                ["Dl_Status_Interrupted"] = "Interrupted",
                ["Dl_Err_AccessDenied"] = "Access denied at destination",
                ["Dl_Err_NoSpace"] = "Not enough disk space",
                ["Dl_Err_NameTooLong"] = "File name is too long",
                ["Dl_Err_TooLarge"] = "File is too large for the file system",
                ["Dl_Err_Blocked"] = "Blocked by system security check",
                ["Dl_Err_NetFailed"] = "Network connection failed",
                ["Dl_Err_NetTimeout"] = "Network timed out",
                ["Dl_Err_NetDisconnected"] = "Network disconnected",
                ["Dl_Err_ServerDown"] = "Server unavailable",
                ["Dl_Err_ServerError"] = "Server returned an error",
                ["Dl_Err_ServerForbidden"] = "Access denied by server",
                ["Dl_FileTypeChoice"] = "File ({0})",

                // Toasts & General Messages
                ["Toast_WebViewInitWarn"] = "WebView2 initialization warning: {0}",
                ["Toast_SelectDownloadsFolder"] = "Select your Downloads folder to allow opening in File Explorer.",
                ["Toast_SavedInDownloadsRun"] = "Saved to Downloads ({0}). Run it from the opened folder.",
                ["Toast_CannotpickDest"] = "Could not select destination: {0}",
                ["Toast_NoClosedTabs"] = "No recently closed tabs.",
                ["Toast_TabsFavorited"] = "{0} tab(s) added to favorites.",
                ["Toast_OpenSiteBeforeSetAside"] = "Open at least one website before setting tabs aside.",
                ["Toast_TabsSetAside"] = "{0} tab(s) set aside. Click 'Tabs you've set aside' to restore them.",
                ["Toast_ReadingViewFailed"] = "Could not open this page in reading view.",
                ["Toast_AddedReadingList"] = "Added to Reading List in Hub.",
                ["Toast_AddedFavorites"] = "Page saved to Favorites.",
                ["Toast_OpenWebForNotes"] = "Open a web page to add notes.",
                ["Toast_NotesCaptureFailed"] = "Could not capture the page for Web Notes.",
                ["Toast_OpenWebForShare"] = "Open a web page to share.",
                ["Share_Description"] = "Shared via Klyra Spartan",
                ["Toast_OpenWebForPrint"] = "Open a web page before printing.",
                ["Toast_OpenWebForPin"] = "Open a web page to pin it to Start.",
                ["Toast_PinnedToStart"] = "Page pinned to Start!",
                ["Toast_PinToStartFailed"] = "Could not pin this page to Start.",
                ["Toast_BrowsingDataCleared"] = "Selected browsing data cleared.",
                ["Toast_SessionExpired"] = "Your Klyra Account session expired. Please sign in again.",
                ["Toast_UpdatingAvatar"] = "Updating profile picture...",
                ["Toast_AvatarUpdated"] = "Profile picture updated!",
                ["Toast_SignedOut"] = "Signed out of your Klyra Account.",
                ["Toast_ConnectedAs"] = "Signed in as {0}. Klyra Sync active.",
                ["Toast_2FaEnabled"] = "Two-step verification (2FA) enabled!",

                // Account Toolbar Flyout & App Updates
                ["AccFlyout_SignOutTitle"] = "Sync Klyra Spartan",
                ["AccFlyout_SignOutDesc"] = "Sign in to keep your favorites, set-aside tabs, history, and autofill synchronized.",
                ["AccFlyout_SignInBtn"] = "Sign in with Klyra Account",
                ["AccFlyout_CreateBtn"] = "Create account",
                ["AccFlyout_ChangeAvatarTooltip"] = "Change profile picture",
                ["AccFlyout_SyncNow"] = "Sync now",
                ["AccFlyout_AccountSettings"] = "Account settings",
                ["AccFlyout_CheckUpdates"] = "Check for app updates",
                ["AccFlyout_SignOut"] = "Sign out",

                // App Update Service & Dialog
                ["Update_CheckingToast"] = "Checking for Klyra Spartan updates...",
                ["Update_AlreadyUpToDateTitle"] = "Klyra Spartan",
                ["Update_AlreadyUpToDateBody"] = "Klyra Spartan is already up to date (version {0}).",
                ["Update_CheckFailedBody"] = "Unable to check for updates right now. Please check your internet connection.",
                ["Update_HeaderBrand"] = "Klyra Spartan Update",
                ["Update_DialogTitle"] = "We found a new browser update.",
                ["Update_VersionTransition"] = "Goes from version {0} to {1}",
                ["Update_BodyReason"] = "Updating is important for bug fixes and browser improvements.",
                ["Update_PrimaryBtn"] = "Download and install now",
                ["Update_SecondaryBtn"] = "Remind me later",
                ["Update_DownloadingPct"] = "Downloading update package... {0:F0}% ({1} of {2})",
                ["Update_DownloadingIndet"] = "Downloading update package... ({0})",
                ["Update_CancelDownload"] = "Cancel download",
                ["Update_LaunchingInstaller"] = "Launching native Windows installer...",
                ["Update_ExeSavedReady"] = "Installer saved to Downloads ({0}). Click below to run it.",
                ["Update_OpenDownloadsBtn"] = "Open Downloads folder",
                ["Update_OpenReleasePageBtn"] = "Open release page",
                ["Update_DownloadError"] = "Failed to download update: {0}",

                // Hub Pane
                ["Hub_Favorites"] = "Favorites",
                ["Hub_ReadingList"] = "Reading list",
                ["Hub_History"] = "History",
                ["Hub_Downloads"] = "Downloads",
                ["Hub_PinTooltip"] = "Pin pane",
                ["Hub_CloseTooltip"] = "Close Hub",
                ["Hub_ImportHtml"] = "Import HTML",
                ["Hub_ExportHtml"] = "Export HTML",
                ["Hub_SearchFavorites"] = "Search favorites",
                ["Hub_FavoritesEmpty"] = "Select ☆ in the address bar to save your favorite sites here.",
                ["Hub_DeleteFavoriteTooltip"] = "Delete favorite",
                ["Hub_ReadingListEmpty"] = "Select ☆ in the address bar and choose Reading List to save articles for later.",
                ["Hub_RemoveReadingTooltip"] = "Remove from reading list",
                ["Hub_ClearAllHistory"] = "Clear all history",
                ["Hub_SearchHistory"] = "Search history",
                ["Hub_HistoryEmpty"] = "Your browsing history will appear here.",
                ["Hub_Hist_LastHour"] = "Last hour",
                ["Hub_Hist_EarlierToday"] = "Earlier today",
                ["Hub_Hist_Yesterday"] = "Yesterday",
                ["Hub_Hist_LastWeek"] = "Last week",
                ["Hub_Hist_Older"] = "Older",
                ["Hub_ClearAllDownloads"] = "Clear all",
                ["Hub_DownloadsEmpty"] = "Files you download from the web will appear here.",
                ["Hub_ImportedSuccess"] = "{0} favorite(s) imported successfully.",
                ["Hub_ImportError"] = "Could not import favorites file.",
                ["Hub_ExportSuccess"] = "Favorites exported successfully!",
                ["Hub_ExportError"] = "Could not export favorites.",
                ["Hub_HistoryCleared"] = "Browsing history cleared.",
                ["Hub_CannotOpenFile"] = "Could not open file directly.",
                ["Hub_HtmlDoc"] = "HTML Document",

                // New Tab View
                ["Ntp_CustomizeTooltip"] = "Customize this page",
                ["Ntp_CustomizeHeader"] = "Customize New Tab",
                ["Ntp_ShowTopSites"] = "Show Top Sites",
                ["Ntp_BlankPage"] = "Blank page",
                ["Ntp_AddSiteBtn"] = "+ Add a site",
                ["Ntp_AddSiteLink"] = "Add a site",
                ["Ntp_ResetDefaultSites"] = "Restore default sites",
                ["Ntp_InPrivateTitle"] = "Browsing InPrivate",
                ["Ntp_InPrivateDesc"] = "When you use InPrivate tabs, your browsing data (like history, temporary internet files, and set-aside tabs) isn't saved on this PC after you close the window.",
                ["Ntp_SearchPlaceholder"] = "Search the web or enter address",
                ["Ntp_SearchTooltip"] = "Search",
                ["Ntp_TopSitesHeader"] = "Top sites",
                ["Ntp_PinSiteTooltip"] = "Pin this site",
                ["Ntp_UnpinSiteTooltip"] = "Unpin this site",
                ["Ntp_EditSite"] = "Edit site",
                ["Ntp_SiteTitleHeader"] = "Title",
                ["Ntp_SiteTitlePlaceholder"] = "e.g., Wikipedia",
                ["Ntp_SiteUrlHeader"] = "Web address (URL)",
                ["Ntp_PinCheckBox"] = "Pin to Top Sites",

                // Set Aside Panel
                ["SetAside_Header"] = "Tabs you've set aside",
                ["SetAside_EmptyTitle"] = "Set your tabs aside",
                ["SetAside_EmptyDesc"] = "Select 'Set these tabs aside' in the top-left corner to save your open tabs and pick up right where you left off later.",
                ["SetAside_OneTab"] = "1 tab",
                ["SetAside_ManyTabs"] = "{0} tabs",
                ["SetAside_RestoreTabs"] = "Restore tabs",
                ["SetAside_MoreActions"] = "More actions",
                ["SetAside_RemoveGroup"] = "Remove group",
                ["SetAside_RemoveSingleTab"] = "Remove tab",
                ["SetAside_FavoritedToast"] = "Tabs added to favorites in folder '{0}'.",
                ["SetAside_FolderPrefix"] = "Tabs from {0}",

                // Error Page Overlay
                ["Err_BlockedTitle"] = "Hmm, we can't open this internal address",
                ["Err_BlockedTabTitle"] = "Blocked address",
                ["Err_BlockedSub"] = "Browser-specific internal pages from other browsers are disabled to keep your Klyra Spartan experience native.",
                ["Err_BlockedBullet"] = "• Use the Hub and Settings (...) menu on Klyra Spartan's top toolbar.",
                ["Err_BlockedTech"] = "The requested protocol is not supported in this browser.",
                ["Err_CodePrefix"] = "Error code: {0}",
                ["Err_OfflineTitle"] = "You're not connected",
                ["Err_OfflineSub"] = "And the web just isn't the same without you.",
                ["Err_OfflineTry"] = "Let's get you back online",
                ["Err_OfflineCables"] = "• Make sure your network cables are plugged in.",
                ["Err_OfflineAirplane"] = "• Make sure you're not in airplane mode and check if Wi-Fi is turned on.",
                ["Err_OfflineRouter"] = "• Restart your router.",
                ["Err_OfflineTech"] = "No active Internet connection right now.",
                ["Err_CertTitle"] = "This site is not secure",
                ["Err_CertSub"] = "This might mean someone's trying to fool you or steal any info you send to the server. Proceed with caution.",
                ["Err_CertClockBullet"] = "• Make sure your computer's date and time are set accurately.",
                ["Err_CertExpired"] = "This website's security certificate has expired or is not yet valid.",
                ["Err_CertNameMismatch"] = "The hostname in the website's security certificate differs from the address you are trying to visit.",
                ["Err_CertRevoked"] = "This website's security certificate has been revoked.",
                ["Err_CertUntrusted"] = "Your PC doesn't trust this website's security certificate.",
                ["Err_ReachTitle"] = "Hmm, we can't reach this page",
                ["Err_ReachTabTitle"] = "Can't reach this page",
                ["Err_TryThis"] = "Try this",
                ["Err_CheckNetBullet"] = "• Make sure you've got the right network connection.",
                ["Err_CheckUrlPrefix"] = "• Make sure you've got the right web address: ",
                ["Err_SearchWebFormat"] = "Search for \"{0}\" on the web",
                ["Err_RefreshBtn"] = "Refresh the page",
                ["Err_NetSettingsBtn"] = "Network settings",
                ["Err_Details"] = "Details",
                ["Err_FailedAccessFormat"] = "Failed to reach {0}",
                ["Err_DnsNotResolved"] = "The DNS address for this website could not be found.",
                ["Err_Timeout"] = "The website took too long to respond.",
                ["Err_ConnReset"] = "The connection to the website was reset.",
                ["Err_ConnRefused"] = "The server refused the connection or is currently unreachable.",
                ["Err_TooManyRedirects"] = "There were too many redirects while trying to open this page.",
                ["Err_GenericFail"] = "We couldn't complete the connection to this webpage.",

                // Web Notes Overlay & Browser Popup Window
                ["Notes_PenTooltip"] = "Ballpoint pen",
                ["Notes_HighlighterTooltip"] = "Highlighter",
                ["Notes_EraserTooltip"] = "Eraser",
                ["Notes_TypedNoteTooltip"] = "Add a typed note",
                ["Notes_ColorRed"] = "Red",
                ["Notes_ColorYellow"] = "Yellow",
                ["Notes_ColorBlue"] = "Blue",
                ["Notes_ColorGreen"] = "Green",
                ["Notes_ColorBlack"] = "Black",
                ["Notes_ClearInk"] = "Clear ink",
                ["Notes_SaveTooltip"] = "Save web note image",
                ["Notes_ExitTooltip"] = "Exit Web Notes",
                ["Notes_Exit"] = "Exit",
                ["Notes_NoteHeader"] = "Note {0}",
                ["Notes_NotePlaceholder"] = "Type a note...",
                ["Notes_PngImage"] = "PNG Image",
                ["Notes_SavedSuccess"] = "Web Note saved successfully!",
                ["Notes_SaveError"] = "Could not save Web Note.",
                ["Popup_OpenInTabTooltip"] = "Open in a new tab",
                ["Popup_CloseTooltip"] = "Close window",
                ["Popup_ResizeTooltip"] = "Resize window",

                // Native WebView2 Context Menu & JS/Auth Dialogs
                ["WvCtx_OpenLinkNewTab"] = "Open link in new tab",
                ["WvCtx_OpenLinkNewWin"] = "Open link in new window",
                ["WvCtx_CopyLink"] = "Copy link",
                ["WvCtx_OpenImgNewTab"] = "Open image in new tab",
                ["WvCtx_SaveImgAs"] = "Save image as",
                ["WvCtx_CopyImg"] = "Copy image",
                ["WvCtx_CopyImgLink"] = "Copy image link",
                ["WvCtx_Cut"] = "Cut",
                ["WvCtx_Copy"] = "Copy",
                ["WvCtx_Paste"] = "Paste",
                ["WvCtx_SelectAll"] = "Select all",
                ["WvCtx_Inspect"] = "Inspect element",
                ["WvDlg_ThisPage"] = "This page",
                ["WvDlg_BeforeUnloadBody"] = "Changes you made may not be saved if you leave this page.",
                ["WvDlg_Says"] = "{0} says",
                ["WvDlg_Asks"] = "{0} asks",
                ["WvDlg_Prompts"] = "{0} prompts for input",
                ["WvDlg_LeaveTitle"] = "Leave this page?",
                ["WvDlg_LeaveBtn"] = "Leave",
                ["WvDlg_StayBtn"] = "Stay",
                ["WvDlg_AuthUserHeader"] = "Username",
                ["WvDlg_AuthUserPlaceholder"] = "Username",
                ["WvDlg_AuthPassHeader"] = "Password",
                ["WvDlg_AuthServerPrompt"] = "The server {0} requires a username and password.",
                ["WvDlg_AuthTitle"] = "Klyra Spartan Security",
                ["WvDlg_SignInBtn"] = "Sign in",

                // Settings Pane
                ["Set_Header"] = "Settings",
                ["Set_CloseTooltip"] = "Close settings",
                ["Set_AccSection"] = "Account and sync",
                ["Set_AccSignedOutDesc"] = "Sign in with your Klyra Account to sync favorites, set-aside tabs, history, autofill, and settings.",
                ["Set_SignInBtn"] = "Sign in",
                ["Set_CreateAccBtn"] = "Create account",
                ["Set_ChangePhotoLink"] = "Change photo",
                ["Set_RemovePhotoLink"] = "Remove photo",
                ["Set_SyncMasterHeader"] = "Sync favorites, set-aside tabs, and settings",
                ["Set_SyncHistHeader"] = "Sync history and form autofill",
                ["Set_RecoveryEmailLabel"] = "Recovery email",
                ["Set_NoneConfigured"] = "None configured",
                ["Set_ChangeLink"] = "Change",
                ["Set_NewRecoveryHeader"] = "New recovery email",
                ["Set_CurrentPwdRequired"] = "Current password (required)",
                ["Set_CurrentPwdPlaceholder"] = "Enter your current password",
                ["Set_2FaHeader"] = "Two-step verification (2FA) via email",
                ["Set_2FaEnablePrompt"] = "Confirm your current password to send the 2FA activation code:",
                ["Set_2FaDisablePrompt"] = "Confirm your current password to turn off two-step verification:",
                ["Set_ConfirmBtn"] = "Confirm",
                ["Set_ManagePortal"] = "Manage on Web Portal",
                ["Set_ClearCloudBtn"] = "Clear cloud data",
                ["Set_DeleteAccBtn"] = "Delete account",
                ["Set_ClearCloudWarn"] = "This permanently deletes your favorites, set-aside tabs, settings, history, and autofill entries stored in Klyra Sync (your local data on this device will remain). This cannot be undone.",
                ["Set_TypeYesClearHeader"] = "Type \"yes\" to confirm clearing cloud data:",
                ["Set_ConfirmClearCloudBtn"] = "Clear cloud",
                ["Set_DeleteAccWarn"] = "Are you sure? This permanently deletes your Klyra Account, active sessions, and all cloud sync data. This cannot be undone.",
                ["Set_TypeYesDeleteHeader"] = "Type \"yes\" to confirm permanent deletion:",
                ["Set_ConfirmDeleteBtn"] = "Delete permanently",
                ["Set_LanguageHeader"] = "Language",
                ["Set_Lang_System"] = "Windows default (Automatic)",
                ["Set_Lang_PtBr"] = "Português (Brasil)",
                ["Set_Lang_EnUs"] = "English",
                ["Set_Lang_EsEs"] = "Español",
                ["Set_ThemeHeader"] = "Choose a theme",
                ["Set_ThemeLight"] = "Light",
                ["Set_ThemeDark"] = "Dark",
                ["Set_OpenWithHeader"] = "Open Klyra Spartan with",
                ["Set_OpenNewTab"] = "New tab page",
                ["Set_OpenHomePage"] = "Home page",
                ["Set_ShowHomeToggle"] = "Show the Home button",
                ["Set_ShowFavBarToggle"] = "Show the favorites bar",
                ["Set_AutofillSection"] = "Form autofill",
                ["Set_AutofillToggle"] = "Save and suggest form entries",
                ["Set_ManageAutofillBtn"] = "Manage saved entries",
                ["Set_AddProfileLink"] = "+ Add profile",
                ["Set_DeleteAllLink"] = "Delete all",
                ["Set_AfName"] = "Full name",
                ["Set_AfEmail"] = "Email",
                ["Set_AfPhone"] = "Phone",
                ["Set_AfAddress"] = "Address",
                ["Set_AfPostal"] = "Postal / ZIP code",
                ["Set_AfEmpty"] = "No saved form entries.",
                ["Set_SearchEngineHeader"] = "Search in the address bar with",
                ["Set_BingDefault"] = "Bing (default)",
                ["Set_ClearDataSection"] = "Clear browsing data",
                ["Set_ChooseWhatToClear"] = "Choose what to clear",
                ["Set_ChkHistory"] = "Browsing history",
                ["Set_ChkCookies"] = "Cookies and saved website data",
                ["Set_ChkCache"] = "Cached data and files",
                ["Set_ChkDownloads"] = "Download history",
                ["Set_ChkSetAside"] = "Tabs I've set aside",
                ["Set_ChkAutofill"] = "Form data (Autofill)",
                ["Set_ClearBtn"] = "Clear",
                ["Set_AllClean"] = "All clear!",
                ["Set_AboutHeader"] = "About this app",
                ["Set_AboutDesc"] = "Interface inspired by Microsoft Edge Legacy (1709–20H2) powered by Microsoft Edge WebView2 • Integrated with Klyra Account & Sync.",
                ["Set_UploadingAvatar"] = "Uploading profile picture...",
                ["Set_AvatarUpdated"] = "Profile picture updated!",
                ["Set_AvatarRemoved"] = "Profile picture removed.",
                ["Set_EnterPwdRecovery"] = "Enter your current password to update your recovery email.",
                ["Set_RecoveryUpdated"] = "Recovery email updated successfully.",
                ["Set_EnterPwdConfirm"] = "Enter your current password to confirm.",
                ["Set_2FaEnabledMsg"] = "Two-step verification enabled.",
                ["Set_2FaDisabledMsg"] = "Two-step verification disabled.",
                ["Set_TypeYesCloudErr"] = "Type \"yes\" to confirm clearing cloud sync data.",
                ["Set_TypeYesDeleteErr"] = "Type \"yes\" to confirm permanent account deletion.",
                ["Set_AccDeletedMsg"] = "Account permanently deleted.",

                // Sync Status & Account Dialog
                ["Sync_NotConnected"] = "Not signed in",
                ["Sync_Paused"] = "Sync paused",
                ["Sync_Syncing"] = "Syncing...",
                ["Sync_SyncedAt"] = "Synced at {0}",
                ["Sync_Active"] = "Sync active",
                ["Sync_Failed"] = "Sync failed",
                ["Sync_CloudCleared"] = "Cloud sync data cleared.",
                ["AccDlg_SignInTitle"] = "Sign in",
                ["AccDlg_SignInSub"] = "Sync your favorites, set-aside tabs, and settings.",
                ["AccDlg_EmailHeader"] = "Email",
                ["AccDlg_PasswordHeader"] = "Password",
                ["AccDlg_PasswordPlaceholder"] = "Enter your password",
                ["AccDlg_ForgotPwdLink"] = "Forgot your password?",
                ["AccDlg_NoAccount"] = "No account?",
                ["AccDlg_CreateOne"] = "Create one!",
                ["AccDlg_RegisterTitle"] = "Create account",
                ["AccDlg_RegisterSub"] = "Create your free Klyra Account to use Klyra Sync.",
                ["AccDlg_DisplayNameHeader"] = "Display name",
                ["AccDlg_PrimaryEmailHeader"] = "Primary email",
                ["AccDlg_CreateStrongPwd"] = "Create a strong password",
                ["AccDlg_RecoveryOptHeader"] = "Recovery email (optional)",
                ["AccDlg_AgreeDocs"] = "By creating an account, you agree to our terms:",
                ["AccDlg_PrivacyPolicy"] = "Privacy Policy",
                ["AccDlg_TermsOfUse"] = "Terms of Use",
                ["AccDlg_AlreadyHaveAcc"] = "Already have an account? Sign in",
                ["AccDlg_VerifyEmailTitle"] = "Confirm your email",
                ["AccDlg_VerifyEmailSent"] = "We sent a 6-digit numeric code to {0}. Enter it below to activate your account (valid for 10 minutes).",
                ["AccDlg_VerifyCodeHeader"] = "Verification code (6 digits)",
                ["AccDlg_ResendCooldown"] = "Resend code ({0}s)",
                ["AccDlg_ResendCode"] = "Resend code",
                ["AccDlg_VerifyAndFinish"] = "Verify and finish",
                ["AccDlg_2FaTitle"] = "Verify your identity",
                ["AccDlg_2FaSent"] = "We sent a 6-digit numeric code to {0}. Enter it below to sign in.",
                ["AccDlg_2FaEnableSent"] = "Enter the 6-digit code sent to {0} to finish enabling two-step verification.",
                ["AccDlg_SecurityCodeHeader"] = "Security code (6 digits)",
                ["AccDlg_VerifyBtn"] = "Verify",
                ["AccDlg_RecoverTitle"] = "Recover your account",
                ["AccDlg_RecoverSub"] = "Enter your Klyra Account email and choose where to receive the one-time verification code.",
                ["AccDlg_AccountEmailHeader"] = "Account email",
                ["AccDlg_SendCodeTo"] = "Send code to:",
                ["AccDlg_PrimaryEmailRadio"] = "Primary account email",
                ["AccDlg_RecoveryEmailRadio"] = "Registered recovery email",
                ["AccDlg_SendCodeBtn"] = "Send code",
                ["AccDlg_ResetTitle"] = "Reset password",
                ["AccDlg_ResetSub"] = "Enter the 6-digit code emailed to you and choose a new password.",
                ["AccDlg_NewPwdHeader"] = "New password",
                ["AccDlg_ConfirmPwdHeader"] = "Confirm new password",
                ["AccDlg_ResetSubmitBtn"] = "Reset password",
                ["AccDlg_Err_FillLogin"] = "Please enter your email and password to sign in.",
                ["AccDlg_Err_FillRegister"] = "Please enter your display name, primary email, and a password.",
                ["AccDlg_Err_Enter6Digit"] = "Enter the 6-digit numeric code sent to your email.",
                ["AccDlg_Err_PendingExpired"] = "Your temporary verification session expired. Go back and submit signup again.",
                ["AccDlg_CodeResent"] = "A new verification code has been sent to your email.",
                ["AccDlg_Err_EnterEmail"] = "Enter your Klyra Account email.",
                ["AccDlg_Err_EnterNewPwd"] = "Enter your new password.",
                ["AccDlg_Err_PwdMismatch"] = "Password confirmation does not match the new password.",
                ["AccDlg_PwdResetDoneSuffix"] = " Please sign in with your new password.",
                ["Rv_TitleFallback"] = "Reading View",
                ["Rv_ExtractError"] = "Could not extract reading view content from this page.",
                ["Rv_RenderError"] = "Could not render simplified content for this page.",
                ["Drop_EmptySelection"] = "No readable files were found in the dropped items.",
                ["Drop_TooLarge"] = "Dropped files exceed the 256 MB per-drop transfer limit.",
                ["Drop_TooManyFiles"] = "Reached the 500-file limit when dropping folders.",
                ["Drop_Failed"] = "Could not deliver dropped files to this webpage: {0}"
            };
        }

        // =====================================================================
        // ESPAÑOL — es-ES
        // =====================================================================
        private static Dictionary<string, string> BuildEsEsDictionary()
        {
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                // General & Relative Time
                ["Common_Save"] = "Guardar",
                ["Common_Cancel"] = "Cancelar",
                ["Common_Close"] = "Cerrar",
                ["Common_Back"] = "Volver",
                ["Common_Remove"] = "Quitar",
                ["Common_Add"] = "Agregar",
                ["Common_Yes"] = "Sí",
                ["Common_No"] = "No",
                ["Common_OK"] = "Aceptar",
                ["Common_On"] = "Activado",
                ["Common_Off"] = "Desactivado",
                ["Common_Loading"] = "Cargando...",
                ["Time_JustNow"] = "justo ahora",
                ["Time_1MinAgo"] = "hace 1 minuto",
                ["Time_NMinAgo"] = "hace {0} minutos",
                ["Time_1HourAgo"] = "hace 1 hora",
                ["Time_NHoursAgo"] = "hace {0} horas",
                ["Time_Yesterday"] = "ayer",
                ["Time_NDaysAgo"] = "hace {0} días",

                // Tabs, Titlebar & Hover Memory Card
                ["Tab_NewTab"] = "Nueva pestaña",
                ["Tab_NewTabTooltip"] = "Nueva pestaña (Ctrl+T)",
                ["Tab_CloseTooltip"] = "Cerrar pestaña (Ctrl+W)",
                ["Tab_ScrollLeftTooltip"] = "Desplazar pestañas a la izquierda",
                ["Tab_ScrollRightTooltip"] = "Desplazar pestañas a la derecha",
                ["Tab_ShowSetAsideTooltip"] = "Pestañas que apartaste",
                ["Tab_SweepTabsTooltip"] = "Apartar estas pestañas",
                ["Tab_RecentlyClosedTooltip"] = "Pestañas cerradas recientemente (Ctrl+Shift+T)",
                ["Tab_RecentlyClosedHeader"] = "Pestañas cerradas recientemente",
                ["Tab_RecentlyClosedEmpty"] = "No hay pestañas cerradas recientemente",
                ["Tab_ClearList"] = "Borrar lista",
                ["Tab_Ctx_NewTab"] = "Nueva pestaña",
                ["Tab_Ctx_ReopenClosed"] = "Reabrir pestaña cerrada",
                ["Tab_Ctx_Duplicate"] = "Duplicar",
                ["Tab_Ctx_PinUnpin"] = "Anclar / Desanclar pestaña",
                ["Tab_Ctx_RefreshAll"] = "Actualizar todo",
                ["Tab_Ctx_FavoriteAll"] = "Agregar pestañas a favoritos",
                ["Tab_Ctx_CloseTab"] = "Cerrar pestaña",
                ["Tab_Ctx_CloseOthers"] = "Cerrar las demás pestañas",
                ["Tab_Ctx_CloseRight"] = "Cerrar pestañas a la derecha",
                ["Tab_Hover_NewTabSub"] = "Página de nueva pestaña",
                ["Tab_Hover_InPrivateNewTabSub"] = "Navegación InPrivate • Nueva pestaña",
                ["Tab_Hover_ReadingMode"] = "Vista de lectura",
                ["Tab_Hover_ReadingModeDomain"] = "Vista de lectura • {0}",
                ["Tab_Hover_MemoryUsage"] = "Uso de memoria: {0} MB",
                ["Window_CaptionOneMore"] = "{0} y 1 página más",
                ["Window_CaptionManyMore"] = "{0} y {1} páginas más",

                // Toolbar, Address Bar & Security Flyout
                ["Nav_BackTooltip"] = "Atrás (Alt+Flecha izquierda)",
                ["Nav_ForwardTooltip"] = "Adelante (Alt+Flecha derecha)",
                ["Nav_RefreshTooltip"] = "Actualizar (F5)",
                ["Nav_StopTooltip"] = "Detener carga (Esc)",
                ["Nav_HomeTooltip"] = "Inicio",
                ["Addr_Placeholder"] = "Buscar o escribir dirección web",
                ["Addr_RecentSearch"] = "Búsqueda reciente",
                ["Ssl_ButtonTooltip"] = "Ver información del sitio",
                ["Ssl_HeaderDefault"] = "Información de seguridad",
                ["Ssl_SearchOrAddress"] = "Buscar en la Web o escribir dirección",
                ["Ssl_ReadingActive"] = "Vista de lectura activa",
                ["Ssl_HttpsSecure"] = "Conexión cifrada segura (SSL/TLS) con {0}.",
                ["Ssl_HttpUnencrypted"] = "La conexión con este sitio no está cifrada (HTTP). Ten cuidado al introducir datos sensibles.",
                ["Ssl_InternalPage"] = "Página interna del navegador.",
                ["Toolbar_ReadingViewTooltip"] = "Vista de lectura (Ctrl+Shift+R)",
                ["Toolbar_StarTooltip"] = "Agregar a favoritos o a la lista de lectura (Ctrl+D)",
                ["Toolbar_HubTooltip"] = "Hub (Favoritos, lista de lectura, historial y descargas)",
                ["Toolbar_WebNotesTooltip"] = "Agregar notas",
                ["Toolbar_ShareTooltip"] = "Compartir",
                ["Toolbar_AccountTooltip"] = "Klyra Account y sincronización",
                ["Toolbar_SignInTooltip"] = "Iniciar sesión en Klyra Account",
                ["Toolbar_MoreTooltip"] = "Configuración y más (Alt+X)",

                // Star Flyout & Favorites Bar
                ["FavFlyout_Favorites"] = "Favoritos",
                ["FavFlyout_ReadingList"] = "Lista de lectura",
                ["FavFlyout_NameHeader"] = "Nombre",
                ["FavFlyout_SaveInHeader"] = "Guardar en",
                ["FavFlyout_FolderFavorites"] = "Favoritos",
                ["FavFlyout_FolderBar"] = "Barra de favoritos",
                ["FavFlyout_FolderWork"] = "Trabajo y estudio",
                ["FavFlyout_ShowOnBar"] = "Mostrar en la barra de favoritos",
                ["FavBar_EmptyHint"] = "Agrega sitios a la barra de favoritos usando el icono ☆ en la barra de direcciones.",

                // '...' More Menu
                ["Menu_NewTab"] = "Nueva pestaña",
                ["Menu_NewWindow"] = "Nueva ventana",
                ["Menu_NewInPrivate"] = "Nueva ventana InPrivate",
                ["Menu_Zoom"] = "Zoom",
                ["Menu_ZoomOutTooltip"] = "Alejar",
                ["Menu_ZoomResetTooltip"] = "Restablecer zoom (100%)",
                ["Menu_ZoomInTooltip"] = "Acercar",
                ["Menu_FullScreenTooltip"] = "Pantalla completa (F11)",
                ["Menu_Favorites"] = "Favoritos",
                ["Menu_History"] = "Historial",
                ["Menu_FindOnPage"] = "Buscar en la página",
                ["Menu_Print"] = "Imprimir",
                ["Menu_PinToStart"] = "Anclar esta página a Inicio",
                ["Menu_Downloads"] = "Descargas",
                ["Menu_Settings"] = "Configuración",

                // Contextual Bars (Reading View & Find on Page)
                ["ReadingBar_Title"] = "Vista de lectura",
                ["ReadingBar_ThemeLabel"] = "Tema de página:",
                ["ReadingBar_Light"] = "Claro",
                ["ReadingBar_Paper"] = "Papel",
                ["ReadingBar_Dark"] = "Oscuro",
                ["ReadingBar_TextSize"] = "Texto:",
                ["ReadingBar_Exit"] = "Salir de vista de lectura",
                ["FindBar_Placeholder"] = "Buscar en la página",
                ["FindBar_PrevTooltip"] = "Anterior (Shift+Enter)",
                ["FindBar_NextTooltip"] = "Siguiente (Enter)",
                ["FindBar_CloseTooltip"] = "Cerrar barra de búsqueda (Esc)",
                ["FindBar_MatchFound"] = "Coincidencia encontrada",
                ["FindBar_NoMatches"] = "Sin resultados",

                // Bottom Notification Bars (Permissions, Autofill, Downloads)
                ["Perm_DefaultPrompt"] = "¿Quieres permitir que este sitio acceda a este recurso?",
                ["Perm_FormatPrompt"] = "¿Quieres permitir que {0} {1}?",
                ["Perm_Camera"] = "use tu cámara",
                ["Perm_Mic"] = "use tu micrófono",
                ["Perm_Location"] = "acceda a tu ubicación",
                ["Perm_Notifications"] = "muestre notificaciones",
                ["Perm_Clipboard"] = "lea tu portapapeles",
                ["Perm_MultiDownloads"] = "descargue varios archivos automáticamente",
                ["Perm_Files"] = "acceda a los archivos locales seleccionados",
                ["Perm_Generic"] = "use el permiso '{0}'",
                ["Autofill_PromptDefault"] = "¿Quieres guardar estas entradas de formulario para autocompletar?",
                ["Autofill_PromptFormat"] = "¿Quieres guardar '{0}' en el autocompletado de Klyra Spartan?",
                ["Autofill_NotNow"] = "Ahora no",
                ["Autofill_SavedToast"] = "Información guardada en autocompletar.",
                ["Autofill_SavedEntryFallback"] = "Entrada guardada",
                ["Autofill_SecondaryFallback"] = "Autocompletar formularios",
                ["Dl_AskDangerous"] = "¿Qué quieres hacer con {0}? Este tipo de archivo podría dañar tu dispositivo.",
                ["Dl_AskNormal"] = "¿Qué quieres hacer con {0}{1} de {2}?",
                ["Dl_ProgressKnown"] = "Descargando {0}... {1:F0}% ({2} de {3})",
                ["Dl_ProgressUnknown"] = "Descargando {0}... ({1})",
                ["Dl_Completed"] = "Se completó la descarga de {0}.",
                ["Dl_Interrupted"] = "Se interrumpió la descarga de {0}{1}",
                ["Dl_Run"] = "Ejecutar",
                ["Dl_Save"] = "Guardar",
                ["Dl_SaveAs"] = "Guardar como",
                ["Dl_Resume"] = "Reanudar",
                ["Dl_Retry"] = "Reintentar",
                ["Dl_Open"] = "Abrir",
                ["Dl_OpenFile"] = "Abrir archivo",
                ["Dl_OpenFolder"] = "Abrir carpeta",
                ["Dl_ViewDownloads"] = "Ver descargas",
                ["Dl_DismissTooltip"] = "Cerrar barra de descargas",
                ["Dl_Status_AwaitingSize"] = "Esperando confirmación • {0} • {1}",
                ["Dl_Status_Awaiting"] = "Esperando confirmación • {0}",
                ["Dl_Status_DownloadingPct"] = "Descargando ({0:F0}%) • {1} de {2}",
                ["Dl_Status_Downloading"] = "Descargando • {0}",
                ["Dl_Status_Completed"] = "Descargado • {0} • {1}",
                ["Dl_Status_Cancelled"] = "Cancelado",
                ["Dl_Status_InterruptedReason"] = "Interrumpido • {0}",
                ["Dl_Status_Interrupted"] = "Interrumpido",
                ["Dl_Err_AccessDenied"] = "Sin permiso para escribir en el destino",
                ["Dl_Err_NoSpace"] = "Espacio en disco insuficiente",
                ["Dl_Err_NameTooLong"] = "Nombre de archivo demasiado largo",
                ["Dl_Err_TooLarge"] = "Archivo demasiado grande para el sistema de archivos",
                ["Dl_Err_Blocked"] = "Bloqueado por la comprobación de seguridad del sistema",
                ["Dl_Err_NetFailed"] = "Error de conexión de red",
                ["Dl_Err_NetTimeout"] = "Tiempo de espera de red agotado",
                ["Dl_Err_NetDisconnected"] = "Red desconectada",
                ["Dl_Err_ServerDown"] = "Servidor no disponible",
                ["Dl_Err_ServerError"] = "Error devuelto por el servidor",
                ["Dl_Err_ServerForbidden"] = "Acceso denegado por el servidor",
                ["Dl_FileTypeChoice"] = "Archivo ({0})",

                // Toasts & General Messages
                ["Toast_WebViewInitWarn"] = "Aviso al inicializar WebView2: {0}",
                ["Toast_SelectDownloadsFolder"] = "Selecciona tu carpeta Descargas para permitir abrirla en el Explorador de archivos.",
                ["Toast_SavedInDownloadsRun"] = "Archivo guardado en Descargas ({0}). Ejecútalo desde la carpeta abierta.",
                ["Toast_CannotpickDest"] = "No se pudo seleccionar el destino: {0}",
                ["Toast_NoClosedTabs"] = "No hay pestañas cerradas recientemente.",
                ["Toast_TabsFavorited"] = "{0} pestaña(s) agregada(s) a favoritos.",
                ["Toast_OpenSiteBeforeSetAside"] = "Abre al menos un sitio web antes de apartar tus pestañas.",
                ["Toast_TabsSetAside"] = "{0} pestaña(s) apartada(s). Haz clic en 'Pestañas que apartaste' para restaurarlas.",
                ["Toast_ReadingViewFailed"] = "No se pudo abrir esta página en vista de lectura.",
                ["Toast_AddedReadingList"] = "Agregado a la lista de lectura en el Hub.",
                ["Toast_AddedFavorites"] = "Página guardada en Favoritos.",
                ["Toast_OpenWebForNotes"] = "Abre una página web para agregar notas.",
                ["Toast_NotesCaptureFailed"] = "No se pudo capturar la página para Notas web.",
                ["Toast_OpenWebForShare"] = "Abre una página web para compartir.",
                ["Share_Description"] = "Compartido desde Klyra Spartan",
                ["Toast_OpenWebForPrint"] = "Abre una página web antes de imprimir.",
                ["Toast_OpenWebForPin"] = "Abre una página web para anclarla a Inicio.",
                ["Toast_PinnedToStart"] = "¡Página anclada a Inicio!",
                ["Toast_PinToStartFailed"] = "No se pudo anclar esta página a Inicio.",
                ["Toast_BrowsingDataCleared"] = "Se borraron los datos de navegación seleccionados.",
                ["Toast_SessionExpired"] = "Tu sesión de Klyra Account expiró. Inicia sesión de nuevo.",
                ["Toast_UpdatingAvatar"] = "Actualizando foto de perfil...",
                ["Toast_AvatarUpdated"] = "¡Foto de perfil actualizada!",
                ["Toast_SignedOut"] = "Cerraste sesión en tu Klyra Account.",
                ["Toast_ConnectedAs"] = "Conectado como {0}. Klyra Sync activo.",
                ["Toast_2FaEnabled"] = "¡Verificación en dos pasos (2FA) activada!",

                // Account Toolbar Flyout & App Updates
                ["AccFlyout_SignOutTitle"] = "Sincronizar Klyra Spartan",
                ["AccFlyout_SignOutDesc"] = "Inicia sesión para mantener sincronizados tus favoritos, pestañas apartadas, historial y autocompletado.",
                ["AccFlyout_SignInBtn"] = "Iniciar sesión con Klyra Account",
                ["AccFlyout_CreateBtn"] = "Crear cuenta",
                ["AccFlyout_ChangeAvatarTooltip"] = "Cambiar foto de perfil",
                ["AccFlyout_SyncNow"] = "Sincronizar ahora",
                ["AccFlyout_AccountSettings"] = "Configuración de la cuenta",
                ["AccFlyout_CheckUpdates"] = "Buscar actualizaciones de la aplicación",
                ["AccFlyout_SignOut"] = "Cerrar sesión",

                // App Update Service & Dialog
                ["Update_CheckingToast"] = "Buscando actualizaciones de Klyra Spartan...",
                ["Update_AlreadyUpToDateTitle"] = "Klyra Spartan",
                ["Update_AlreadyUpToDateBody"] = "Klyra Spartan ya está actualizado (versión {0}).",
                ["Update_CheckFailedBody"] = "No se pudieron buscar actualizaciones en este momento. Comprueba tu conexión a Internet.",
                ["Update_HeaderBrand"] = "Actualización de Klyra Spartan",
                ["Update_DialogTitle"] = "Encontramos una nueva actualización del navegador.",
                ["Update_VersionTransition"] = "Pasa de la versión {0} a {1}",
                ["Update_BodyReason"] = "Actualizar es importante para corregir errores y mejorar el navegador.",
                ["Update_PrimaryBtn"] = "Descargar e instalar ahora",
                ["Update_SecondaryBtn"] = "Recordármelo más tarde",
                ["Update_DownloadingPct"] = "Descargando paquete de actualización... {0:F0}% ({1} de {2})",
                ["Update_DownloadingIndet"] = "Descargando paquete de actualización... ({0})",
                ["Update_CancelDownload"] = "Cancelar descarga",
                ["Update_LaunchingInstaller"] = "Iniciando el instalador nativo de Windows...",
                ["Update_ExeSavedReady"] = "Instalador guardado en Descargas ({0}). Haz clic abajo para ejecutarlo.",
                ["Update_OpenDownloadsBtn"] = "Abrir carpeta Descargas",
                ["Update_OpenReleasePageBtn"] = "Abrir página de la versión",
                ["Update_DownloadError"] = "Error al descargar la actualización: {0}",

                // Hub Pane
                ["Hub_Favorites"] = "Favoritos",
                ["Hub_ReadingList"] = "Lista de lectura",
                ["Hub_History"] = "Historial",
                ["Hub_Downloads"] = "Descargas",
                ["Hub_PinTooltip"] = "Anclar panel",
                ["Hub_CloseTooltip"] = "Cerrar Hub",
                ["Hub_ImportHtml"] = "Importar HTML",
                ["Hub_ExportHtml"] = "Exportar HTML",
                ["Hub_SearchFavorites"] = "Buscar en favoritos",
                ["Hub_FavoritesEmpty"] = "Selecciona ☆ en la barra de direcciones para guardar tus sitios favoritos aquí.",
                ["Hub_DeleteFavoriteTooltip"] = "Eliminar favorito",
                ["Hub_ReadingListEmpty"] = "Selecciona ☆ en la barra de direcciones y elige Lista de lectura para guardar artículos para después.",
                ["Hub_RemoveReadingTooltip"] = "Quitar de la lista de lectura",
                ["Hub_ClearAllHistory"] = "Borrar todo el historial",
                ["Hub_SearchHistory"] = "Buscar en el historial",
                ["Hub_HistoryEmpty"] = "Tu historial de navegación aparecerá aquí.",
                ["Hub_Hist_LastHour"] = "Última hora",
                ["Hub_Hist_EarlierToday"] = "Hoy más temprano",
                ["Hub_Hist_Yesterday"] = "Ayer",
                ["Hub_Hist_LastWeek"] = "Semana pasada",
                ["Hub_Hist_Older"] = "Más antiguos",
                ["Hub_ClearAllDownloads"] = "Borrar todo",
                ["Hub_DownloadsEmpty"] = "Los archivos descargados de la Web aparecerán aquí.",
                ["Hub_ImportedSuccess"] = "{0} favorito(s) importado(s) correctamente.",
                ["Hub_ImportError"] = "No se pudo importar el archivo de favoritos.",
                ["Hub_ExportSuccess"] = "¡Favoritos exportados correctamente!",
                ["Hub_ExportError"] = "No se pudieron exportar los favoritos.",
                ["Hub_HistoryCleared"] = "Historial de navegación borrado.",
                ["Hub_CannotOpenFile"] = "No se pudo abrir el archivo directamente.",
                ["Hub_HtmlDoc"] = "Documento HTML",

                // New Tab View
                ["Ntp_CustomizeTooltip"] = "Personalizar esta página",
                ["Ntp_CustomizeHeader"] = "Personalizar nueva pestaña",
                ["Ntp_ShowTopSites"] = "Mostrar sitios principales",
                ["Ntp_BlankPage"] = "Página en blanco",
                ["Ntp_AddSiteBtn"] = "+ Agregar un sitio",
                ["Ntp_AddSiteLink"] = "Agregar un sitio",
                ["Ntp_ResetDefaultSites"] = "Restaurar sitios predeterminados",
                ["Ntp_InPrivateTitle"] = "Navegación InPrivate",
                ["Ntp_InPrivateDesc"] = "Cuando usas pestañas InPrivate, tus datos de navegación (como el historial, archivos temporales de Internet y pestañas apartadas) no se guardan en este equipo después de cerrar la ventana.",
                ["Ntp_SearchPlaceholder"] = "Buscar en la Web o escribir dirección",
                ["Ntp_SearchTooltip"] = "Buscar",
                ["Ntp_TopSitesHeader"] = "Sitios principales",
                ["Ntp_PinSiteTooltip"] = "Anclar este sitio",
                ["Ntp_UnpinSiteTooltip"] = "Desanclar este sitio",
                ["Ntp_EditSite"] = "Editar sitio",
                ["Ntp_SiteTitleHeader"] = "Título",
                ["Ntp_SiteTitlePlaceholder"] = "Ej.: Wikipedia",
                ["Ntp_SiteUrlHeader"] = "Dirección web (URL)",
                ["Ntp_PinCheckBox"] = "Anclar a Sitios principales",

                // Set Aside Panel
                ["SetAside_Header"] = "Pestañas que apartaste",
                ["SetAside_EmptyTitle"] = "Aparta tus pestañas",
                ["SetAside_EmptyDesc"] = "Haz clic en 'Apartar estas pestañas' en la esquina superior izquierda para guardar tus pestañas abiertas y retomarlas más tarde donde las dejaste.",
                ["SetAside_OneTab"] = "1 pestaña",
                ["SetAside_ManyTabs"] = "{0} pestañas",
                ["SetAside_RestoreTabs"] = "Restaurar pestañas",
                ["SetAside_MoreActions"] = "Más acciones",
                ["SetAside_RemoveGroup"] = "Quitar grupo",
                ["SetAside_RemoveSingleTab"] = "Quitar pestaña",
                ["SetAside_FavoritedToast"] = "Pestañas agregadas a favoritos en la carpeta '{0}'.",
                ["SetAside_FolderPrefix"] = "Pestañas de {0}",

                // Error Page Overlay
                ["Err_BlockedTitle"] = "Hmm, no podemos abrir esta dirección interna",
                ["Err_BlockedTabTitle"] = "Dirección bloqueada",
                ["Err_BlockedSub"] = "Las páginas internas exclusivas de otros navegadores están desactivadas para mantener tu experiencia nativa en Klyra Spartan.",
                ["Err_BlockedBullet"] = "• Usa el Hub y el menú Configuración (...) en la barra superior de Klyra Spartan.",
                ["Err_BlockedTech"] = "El protocolo solicitado no es compatible con este navegador.",
                ["Err_CodePrefix"] = "Código de error: {0}",
                ["Err_OfflineTitle"] = "No estás conectado",
                ["Err_OfflineSub"] = "Y la Web simplemente no es lo mismo sin ti.",
                ["Err_OfflineTry"] = "Vamos a conectarte de nuevo",
                ["Err_OfflineCables"] = "• Comprueba que los cables de red estén conectados.",
                ["Err_OfflineAirplane"] = "• Asegúrate de no estar en modo avión y comprueba si el Wi-Fi está encendido.",
                ["Err_OfflineRouter"] = "• Reinicia tu router.",
                ["Err_OfflineTech"] = "No hay conexión activa a Internet en este momento.",
                ["Err_CertTitle"] = "Este sitio no es seguro",
                ["Err_CertSub"] = "Esto podría significar que alguien intenta engañarte o interceptar la información enviada al servidor. Recomendamos precaución.",
                ["Err_CertClockBullet"] = "• Asegúrate de que la fecha y la hora de tu equipo sean correctas.",
                ["Err_CertExpired"] = "El certificado de seguridad de este sitio ha caducado o aún no es válido.",
                ["Err_CertNameMismatch"] = "El nombre de host en el certificado de seguridad difiere de la dirección que intentas visitar.",
                ["Err_CertRevoked"] = "El certificado de seguridad de este sitio ha sido revocado.",
                ["Err_CertUntrusted"] = "Tu equipo no confía en el certificado de seguridad presentado por este sitio.",
                ["Err_ReachTitle"] = "Hmm, no podemos acceder a esta página",
                ["Err_ReachTabTitle"] = "No se puede acceder a esta página",
                ["Err_TryThis"] = "Prueba esto",
                ["Err_CheckNetBullet"] = "• Comprueba tu conexión de red.",
                ["Err_CheckUrlPrefix"] = "• Asegúrate de que la dirección web sea correcta: ",
                ["Err_SearchWebFormat"] = "Buscar \"{0}\" en la Web",
                ["Err_RefreshBtn"] = "Actualizar la página",
                ["Err_NetSettingsBtn"] = "Configuración de red",
                ["Err_Details"] = "Detalles",
                ["Err_FailedAccessFormat"] = "Error al acceder a {0}",
                ["Err_DnsNotResolved"] = "No se pudo encontrar la dirección DNS de este sitio.",
                ["Err_Timeout"] = "El sitio tardó demasiado en responder.",
                ["Err_ConnReset"] = "Se restableció la conexión con el sitio.",
                ["Err_ConnRefused"] = "El servidor rechazó la conexión o no está disponible en este momento.",
                ["Err_TooManyRedirects"] = "Hubo demasiadas redirecciones al intentar abrir esta página.",
                ["Err_GenericFail"] = "No se pudo completar la conexión con esta página web.",

                // Web Notes Overlay & Browser Popup Window
                ["Notes_PenTooltip"] = "Bolígrafo",
                ["Notes_HighlighterTooltip"] = "Marcador",
                ["Notes_EraserTooltip"] = "Borrador",
                ["Notes_TypedNoteTooltip"] = "Agregar una nota escrita",
                ["Notes_ColorRed"] = "Rojo",
                ["Notes_ColorYellow"] = "Amarillo",
                ["Notes_ColorBlue"] = "Azul",
                ["Notes_ColorGreen"] = "Verde",
                ["Notes_ColorBlack"] = "Negro",
                ["Notes_ClearInk"] = "Borrar trazos",
                ["Notes_SaveTooltip"] = "Guardar imagen de la nota",
                ["Notes_ExitTooltip"] = "Salir de Notas web",
                ["Notes_Exit"] = "Salir",
                ["Notes_NoteHeader"] = "Nota {0}",
                ["Notes_NotePlaceholder"] = "Escribe una nota...",
                ["Notes_PngImage"] = "Imagen PNG",
                ["Notes_SavedSuccess"] = "¡Nota web guardada correctamente!",
                ["Notes_SaveError"] = "No se pudo guardar la nota web.",
                ["Popup_OpenInTabTooltip"] = "Abrir en una nueva pestaña",
                ["Popup_CloseTooltip"] = "Cerrar ventana",
                ["Popup_ResizeTooltip"] = "Cambiar tamaño de ventana",

                // Native WebView2 Context Menu & JS/Auth Dialogs
                ["WvCtx_OpenLinkNewTab"] = "Abrir vínculo en nueva pestaña",
                ["WvCtx_OpenLinkNewWin"] = "Abrir vínculo en nueva ventana",
                ["WvCtx_CopyLink"] = "Copiar vínculo",
                ["WvCtx_OpenImgNewTab"] = "Abrir imagen en nueva pestaña",
                ["WvCtx_SaveImgAs"] = "Guardar imagen como",
                ["WvCtx_CopyImg"] = "Copiar imagen",
                ["WvCtx_CopyImgLink"] = "Copiar vínculo de imagen",
                ["WvCtx_Cut"] = "Cortar",
                ["WvCtx_Copy"] = "Copiar",
                ["WvCtx_Paste"] = "Pegar",
                ["WvCtx_SelectAll"] = "Seleccionar todo",
                ["WvCtx_Inspect"] = "Inspeccionar elemento",
                ["WvDlg_ThisPage"] = "Esta página",
                ["WvDlg_BeforeUnloadBody"] = "Es posible que los cambios realizados no se guarden si sales de esta página.",
                ["WvDlg_Says"] = "{0} dice",
                ["WvDlg_Asks"] = "{0} pregunta",
                ["WvDlg_Prompts"] = "{0} solicita información",
                ["WvDlg_LeaveTitle"] = "¿Salir de esta página?",
                ["WvDlg_LeaveBtn"] = "Salir",
                ["WvDlg_StayBtn"] = "Permanecer",
                ["WvDlg_AuthUserHeader"] = "Nombre de usuario",
                ["WvDlg_AuthUserPlaceholder"] = "Usuario",
                ["WvDlg_AuthPassHeader"] = "Contraseña",
                ["WvDlg_AuthServerPrompt"] = "El servidor {0} requiere nombre de usuario y contraseña.",
                ["WvDlg_AuthTitle"] = "Seguridad de Klyra Spartan",
                ["WvDlg_SignInBtn"] = "Iniciar sesión",

                // Settings Pane
                ["Set_Header"] = "Configuración",
                ["Set_CloseTooltip"] = "Cerrar configuración",
                ["Set_AccSection"] = "Cuenta y sincronización",
                ["Set_AccSignedOutDesc"] = "Inicia sesión con tu Klyra Account para sincronizar favoritos, pestañas apartadas, historial, autocompletado y configuración.",
                ["Set_SignInBtn"] = "Iniciar sesión",
                ["Set_CreateAccBtn"] = "Crear cuenta",
                ["Set_ChangePhotoLink"] = "Cambiar foto",
                ["Set_RemovePhotoLink"] = "Quitar foto",
                ["Set_SyncMasterHeader"] = "Sincronizar favoritos, pestañas apartadas y configuración",
                ["Set_SyncHistHeader"] = "Sincronizar historial y autocompletado de formularios",
                ["Set_RecoveryEmailLabel"] = "Correo de recuperación",
                ["Set_NoneConfigured"] = "Ninguno configurado",
                ["Set_ChangeLink"] = "Cambiar",
                ["Set_NewRecoveryHeader"] = "Nuevo correo de recuperación",
                ["Set_CurrentPwdRequired"] = "Contraseña actual (obligatoria)",
                ["Set_CurrentPwdPlaceholder"] = "Introduce tu contraseña actual",
                ["Set_2FaHeader"] = "Verificación en dos pasos (2FA) por correo",
                ["Set_2FaEnablePrompt"] = "Confirma tu contraseña actual para enviar el código de activación de 2FA:",
                ["Set_2FaDisablePrompt"] = "Confirma tu contraseña actual para desactivar la verificación en dos pasos:",
                ["Set_ConfirmBtn"] = "Confirmar",
                ["Set_ManagePortal"] = "Administrar en el Portal Web",
                ["Set_ClearCloudBtn"] = "Borrar datos de la nube",
                ["Set_DeleteAccBtn"] = "Eliminar cuenta",
                ["Set_ClearCloudWarn"] = "Esta acción borrará permanentemente tus favoritos, pestañas apartadas, configuración, historial y autocompletados guardados en Klyra Sync (tus datos locales se mantendrán). No se puede deshacer.",
                ["Set_TypeYesClearHeader"] = "Escribe \"yes\" para confirmar el borrado de la nube:",
                ["Set_ConfirmClearCloudBtn"] = "Borrar nube",
                ["Set_DeleteAccWarn"] = "¿Estás seguro? Esta acción elimina permanentemente tu Klyra Account, sesiones activas y todos los datos sincronizados en la nube. No se puede deshacer.",
                ["Set_TypeYesDeleteHeader"] = "Escribe \"yes\" para confirmar la eliminación permanente:",
                ["Set_ConfirmDeleteBtn"] = "Eliminar permanentemente",
                ["Set_LanguageHeader"] = "Idioma",
                ["Set_Lang_System"] = "Predeterminado de Windows (Automático)",
                ["Set_Lang_PtBr"] = "Português (Brasil)",
                ["Set_Lang_EnUs"] = "English",
                ["Set_Lang_EsEs"] = "Español",
                ["Set_ThemeHeader"] = "Elegir un tema",
                ["Set_ThemeLight"] = "Claro",
                ["Set_ThemeDark"] = "Oscuro",
                ["Set_OpenWithHeader"] = "Abrir Klyra Spartan con",
                ["Set_OpenNewTab"] = "Página de nueva pestaña",
                ["Set_OpenHomePage"] = "Página de inicio",
                ["Set_ShowHomeToggle"] = "Mostrar el botón Inicio",
                ["Set_ShowFavBarToggle"] = "Mostrar la barra de favoritos",
                ["Set_AutofillSection"] = "Autocompletar (Formularios)",
                ["Set_AutofillToggle"] = "Guardar y sugerir entradas de formularios",
                ["Set_ManageAutofillBtn"] = "Administrar entradas guardadas",
                ["Set_AddProfileLink"] = "+ Agregar perfil",
                ["Set_DeleteAllLink"] = "Borrar todos",
                ["Set_AfName"] = "Nombre completo",
                ["Set_AfEmail"] = "Correo electrónico",
                ["Set_AfPhone"] = "Teléfono",
                ["Set_AfAddress"] = "Dirección",
                ["Set_AfPostal"] = "Código postal",
                ["Set_AfEmpty"] = "No hay entradas de formulario guardadas.",
                ["Set_SearchEngineHeader"] = "Buscar en la barra de direcciones con",
                ["Set_BingDefault"] = "Bing (predeterminado)",
                ["Set_ClearDataSection"] = "Borrar datos de navegación",
                ["Set_ChooseWhatToClear"] = "Elegir qué borrar",
                ["Set_ChkHistory"] = "Historial de navegación",
                ["Set_ChkCookies"] = "Cookies y datos de sitios guardados",
                ["Set_ChkCache"] = "Datos y archivos en caché",
                ["Set_ChkDownloads"] = "Historial de descargas",
                ["Set_ChkSetAside"] = "Pestañas que aparté",
                ["Set_ChkAutofill"] = "Datos de formularios (Autocompletar)",
                ["Set_ClearBtn"] = "Borrar",
                ["Set_AllClean"] = "¡Todo limpio!",
                ["Set_AboutHeader"] = "Acerca de esta aplicación",
                ["Set_AboutDesc"] = "Interfaz inspirada en Microsoft Edge Legacy (1709–20H2) con motor Microsoft Edge WebView2 • Integrado con Klyra Account & Sync.",
                ["Set_UploadingAvatar"] = "Subiendo foto de perfil...",
                ["Set_AvatarUpdated"] = "¡Foto de perfil actualizada!",
                ["Set_AvatarRemoved"] = "Foto de perfil eliminada.",
                ["Set_EnterPwdRecovery"] = "Introduce tu contraseña actual para actualizar el correo de recuperación.",
                ["Set_RecoveryUpdated"] = "Correo de recuperación actualizado correctamente.",
                ["Set_EnterPwdConfirm"] = "Introduce tu contraseña actual para confirmar.",
                ["Set_2FaEnabledMsg"] = "Verificación en dos pasos activada.",
                ["Set_2FaDisabledMsg"] = "Verificación en dos pasos desactivada.",
                ["Set_TypeYesCloudErr"] = "Escribe exactamente \"yes\" para confirmar el borrado de los datos en la nube.",
                ["Set_TypeYesDeleteErr"] = "Escribe exactamente \"yes\" para confirmar la eliminación permanente de la cuenta.",
                ["Set_AccDeletedMsg"] = "Cuenta eliminada permanentemente.",

                // Sync Status & Account Dialog
                ["Sync_NotConnected"] = "Sin iniciar sesión",
                ["Sync_Paused"] = "Sincronización en pausa",
                ["Sync_Syncing"] = "Sincronizando...",
                ["Sync_SyncedAt"] = "Sincronizado a las {0}",
                ["Sync_Active"] = "Sincronización activa",
                ["Sync_Failed"] = "Error al sincronizar",
                ["Sync_CloudCleared"] = "Datos sincronizados en la nube borrados correctamente.",
                ["AccDlg_SignInTitle"] = "Iniciar sesión",
                ["AccDlg_SignInSub"] = "Sincroniza tus favoritos, pestañas apartadas y configuración.",
                ["AccDlg_EmailHeader"] = "Correo electrónico",
                ["AccDlg_PasswordHeader"] = "Contraseña",
                ["AccDlg_PasswordPlaceholder"] = "Introduce tu contraseña",
                ["AccDlg_ForgotPwdLink"] = "¿Olvidaste tu contraseña?",
                ["AccDlg_NoAccount"] = "¿No tienes cuenta?",
                ["AccDlg_CreateOne"] = "¡Crea una!",
                ["AccDlg_RegisterTitle"] = "Crear cuenta",
                ["AccDlg_RegisterSub"] = "Crea tu Klyra Account gratuita para usar Klyra Sync.",
                ["AccDlg_DisplayNameHeader"] = "Nombre para mostrar",
                ["AccDlg_PrimaryEmailHeader"] = "Correo principal",
                ["AccDlg_CreateStrongPwd"] = "Crea una contraseña segura",
                ["AccDlg_RecoveryOptHeader"] = "Correo de recuperación (opcional)",
                ["AccDlg_AgreeDocs"] = "Al crear una cuenta, aceptas nuestros documentos:",
                ["AccDlg_PrivacyPolicy"] = "Política de privacidad",
                ["AccDlg_TermsOfUse"] = "Términos de uso",
                ["AccDlg_AlreadyHaveAcc"] = "¿Ya tienes una cuenta? Iniciar sesión",
                ["AccDlg_VerifyEmailTitle"] = "Confirma tu correo",
                ["AccDlg_VerifyEmailSent"] = "Enviamos un código numérico de 6 dígitos a {0}. Introdúcelo abajo para activar tu cuenta (válido por 10 minutos).",
                ["AccDlg_VerifyCodeHeader"] = "Código de verificación (6 dígitos)",
                ["AccDlg_ResendCooldown"] = "Reenviar código ({0}s)",
                ["AccDlg_ResendCode"] = "Reenviar código",
                ["AccDlg_VerifyAndFinish"] = "Verificar y finalizar",
                ["AccDlg_2FaTitle"] = "Verifica tu identidad",
                ["AccDlg_2FaSent"] = "Enviamos un código numérico de 6 dígitos a {0}. Introdúcelo abajo para iniciar sesión.",
                ["AccDlg_2FaEnableSent"] = "Introduce el código de 6 dígitos enviado a {0} para completar la activación de la verificación en dos pasos.",
                ["AccDlg_SecurityCodeHeader"] = "Código de seguridad (6 dígitos)",
                ["AccDlg_VerifyBtn"] = "Verificar",
                ["AccDlg_RecoverTitle"] = "Recuperar tu cuenta",
                ["AccDlg_RecoverSub"] = "Introduce el correo de tu Klyra Account y elige dónde recibir el código de un solo uso.",
                ["AccDlg_AccountEmailHeader"] = "Correo de la cuenta",
                ["AccDlg_SendCodeTo"] = "Enviar código a:",
                ["AccDlg_PrimaryEmailRadio"] = "Correo principal de la cuenta",
                ["AccDlg_RecoveryEmailRadio"] = "Correo de recuperación registrado",
                ["AccDlg_SendCodeBtn"] = "Enviar código",
                ["AccDlg_ResetTitle"] = "Restablecer contraseña",
                ["AccDlg_ResetSub"] = "Introduce el código de 6 dígitos recibido por correo y define tu nueva contraseña.",
                ["AccDlg_NewPwdHeader"] = "Nueva contraseña",
                ["AccDlg_ConfirmPwdHeader"] = "Confirmar nueva contraseña",
                ["AccDlg_ResetSubmitBtn"] = "Restablecer contraseña",
                ["AccDlg_Err_FillLogin"] = "Introduce tu correo y contraseña para iniciar sesión.",
                ["AccDlg_Err_FillRegister"] = "Introduce tu nombre para mostrar, correo principal y una contraseña.",
                ["AccDlg_Err_Enter6Digit"] = "Introduce el código numérico de 6 dígitos enviado a tu correo.",
                ["AccDlg_Err_PendingExpired"] = "La sesión temporal de verificación expiró. Vuelve e inténtalo de nuevo.",
                ["AccDlg_CodeResent"] = "Se ha enviado un nuevo código de verificación a tu correo.",
                ["AccDlg_Err_EnterEmail"] = "Introduce el correo de tu Klyra Account.",
                ["AccDlg_Err_EnterNewPwd"] = "Introduce tu nueva contraseña.",
                ["AccDlg_Err_PwdMismatch"] = "La confirmación no coincide con la nueva contraseña.",
                ["AccDlg_PwdResetDoneSuffix"] = " Inicia sesión con tu nueva contraseña.",
                ["Rv_TitleFallback"] = "Vista de lectura",
                ["Rv_ExtractError"] = "No se pudo extraer la vista de lectura de esta página.",
                ["Rv_RenderError"] = "No se pudo mostrar el contenido simplificado de esta página.",
                ["Drop_EmptySelection"] = "No se encontraron archivos legibles en los elementos arrastrados.",
                ["Drop_TooLarge"] = "Los archivos arrastrados superan el límite máximo de 256 MB por envío.",
                ["Drop_TooManyFiles"] = "Se alcanzó el límite de 500 archivos al arrastrar carpetas.",
                ["Drop_Failed"] = "No se pudieron enviar los archivos arrastrados a esta página: {0}"
            };
        }
    }

    /// <summary>
    /// Concise static shorthand for LocalizationService.Instance.
    /// </summary>
    public static class L
    {
        public static string T(string key) => LocalizationService.Instance.Get(key);
        public static string F(string key, params object[] args) => LocalizationService.Instance.Format(key, args);
    }
}

