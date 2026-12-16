using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FirebirdTraceAnalyzer.Core;
using FirebirdTraceAnalyzer.Enums;
using FirebirdTraceAnalyzer.Interfaces;
using FirebirdTraceAnalyzer.Interfaces.Dialogs;
using FirebirdTraceAnalyzer.Interfaces.EventLinking;
using FirebirdTraceAnalyzer.Interfaces.EventProperties;
using FirebirdTraceAnalyzer.Interfaces.Filtering;
using FirebirdTraceAnalyzer.Interfaces.Remote;
using FirebirdTraceAnalyzer.Interfaces.Reports;
using FirebirdTraceAnalyzer.Interfaces.Searching;
using FirebirdTraceAnalyzer.Interfaces.Sorting;
using FirebirdTraceAnalyzer.Interfaces.Window;
using FirebirdTraceAnalyzer.Localization;
using FirebirdTraceAnalyzer.Models;
using FirebirdTraceAnalyzer.Models.Reports;
using FirebirdTraceAnalyzer.Services.Diagnostics;
using FirebirdTraceAnalyzer.Services.EventProperties;
using FirebirdTraceAnalyzer.Services;
using FirebirdTraceAnalyzer.Services.Persistence;
using FirebirdTraceAnalyzer.Interfaces.Plugins;
using FirebirdTraceAnalyzer.Services.Plugins;
using FirebirdTraceAnalyzer.Services.Shortcuts;
using FirebirdTraceAnalyzer.Services.Sorting;
using FirebirdTraceAnalyzer.Views;
using FirebirdTraceParser.Models.Events;
using FirebirdTraceParser.Models.Results;
using FirebirdTraceParser.Parsing.Engine;
using FirebirdTraceParser.Parsing.PostProcessing;
using NLog;

namespace FirebirdTraceAnalyzer.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    private static readonly Logger Logger = LogManager.GetCurrentClassLogger();

    #region Dependencies (Injected Services)

    private readonly ISettingsService _settingsService;
    private readonly AppSettings _appSettings;
    private readonly UiSectionSettings _uiSettings;
    private readonly IFileDialogService _fileDialogService;
    private readonly CrashReportStore? _crashReportStore;
    private readonly IFileIngestionService? _ingestion;
    private readonly IPluginManagerService _pluginManager;
    private readonly ISortingService _sortingService;
    private readonly IFilteringService _filteringService;
    private readonly ISearchService _searchService;
    private readonly IEventPropertyAccessor _propertyAccessor;
    private readonly IEventChainService _eventChainService;

    // Внедряются через конструктор вместо резолва из App.Services (см. T1/A2 — тестируемость/DIP).
    private readonly Lazy<EventStoreDispatcher>? _storeDispatcher;
    private readonly IEventStoreCoordinator? _storeCoordinator;
    private readonly IParseTelemetry? _telemetry;
    private readonly IWindowProvider? _windowProvider;
    private readonly INavigationService? _navigation;
    private readonly IUpdateCheckService? _updateCheckService;
    private readonly IReportTemplateService? _reportTemplateService;
    private readonly IReportGenerationService? _reportGenerationService;

    /// <summary>Сервис модальных диалогов внутри окна (биндится оверлеем DialogHost).</summary>
    public IDialogService Dialogs { get; }

    #endregion

    #region Collections

    /// <summary>Все события из всех файлов (source of truth)</summary>
    /// <summary>Сколько держать 100%-статус завершения скачивания, чтобы пользователь его увидел.</summary>
    private static readonly TimeSpan DownloadCompletionLingerDelay = TimeSpan.FromSeconds(2);

    private List<EventBase> AllEvents { get; } = [];

    /// <summary>События после применения фильтров и сортировки</summary>
    public RangeObservableCollection<EventBase> VisibleEvents { get; } = [];

    /// <summary>Карточки загруженных файлов</summary>
    public ObservableCollection<FileCardViewModel> FileCards { get; } = [];

    /// <summary>Выделенные карточки загруженных файлов</summary>
    public ObservableCollection<FileCardViewModel> SelectedFileCards { get; } = [];

    /// <summary>Сортировки, сгруппированные по категориям</summary>
    public ObservableCollection<IGrouping<string, SortDescriptor>> AvailableSortsByCategory { get; } = [];
    
    /// <summary>Встроенные шаблоны отчетов</summary>
    public ObservableCollection<ReportTemplate> BuiltInReports { get; } = [];

    /// <summary>Пользовательские шаблоны отчетов</summary>
    public ObservableCollection<ReportTemplate> CustomReports { get; } = [];

    #endregion

    #region State Management

    // События по хешу файла (для быстрого удаления)
    private readonly Dictionary<string, List<EventBase>> _eventsByFileHash = [];

    // Токен отмены загрузки
    private CancellationTokenSource? _loadingCts;

    // ✅ Флаг пакетного обновления (для предотвращения множественных пересчётов)
    private bool _isBatchUpdate;

    // Набор событий изменился (загрузка/закрытие файлов): длительности сессий/подключений нужно
    // пересчитать по общему списку всех файлов. Пересчитывает конвейер фильтров, куда сходятся эти пути.
    private bool _durationsDirty;

    // Флаг завершения первичной загрузки настроек: пока false, изменения видимости секций и
    // режима поиска не сохраняются (иначе LoadSettings перезаписывал бы файл при инициализации).
    private bool _settingsLoaded;

    #endregion

    #region Observable Properties - UI State

    [ObservableProperty] private bool _isTraceFilesSectionVisible;
    [ObservableProperty] private bool _isSearchSectionVisible;
    [ObservableProperty] private bool _isEventsSectionVisible;
    [ObservableProperty] private bool _isStatisticsSectionVisible;
    [ObservableProperty] private bool _isLogsSectionVisible;
    
    [ObservableProperty] private bool _isClassicSearch;

    /// <summary>Режим отображения списка событий: детальные карточки (Full) или плотный список (Compact).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFullCardMode))]
    [NotifyPropertyChangedFor(nameof(IsCompactCardMode))]
    private EventCardViewMode _eventCardViewMode = EventCardViewMode.Full;

    /// <summary>true, когда активен детальный режим карточек.</summary>
    public bool IsFullCardMode => EventCardViewMode == EventCardViewMode.Full;

    /// <summary>true, когда активен плотный (компактный) режим карточек.</summary>
    public bool IsCompactCardMode => EventCardViewMode == EventCardViewMode.Compact;

    /// <summary>Показывать диагностический пункт меню («Статистика парсера»).</summary>
    [ObservableProperty] private bool _isStatisticsMode;
    
    /// <summary>Показывать диагностический пункт меню («Инспектор событий»).</summary>
    [ObservableProperty] private bool _isInspectorMode;

    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private bool _isFileLoading;

    /// <summary>Над окном тащат файлы (drag-over) — показать подсказку «Отпустите файлы для загрузки».</summary>
    [ObservableProperty] private bool _isDragOver;

    /// <summary>Идёт генерация быстрого отчёта — отдельный busy-флаг, чтобы его finally не сбрасывал
    /// состояние загрузки файлов (у них общий гвард команд, но разные операции).</summary>
    [ObservableProperty] private bool _isReportGenerating;
    [ObservableProperty] private double _loadProgress;

    /// <summary>Идёт формирование фильтров/сортировок (тяжёлый расчёт в фоне) — для индикатора загрузки.</summary>
    [ObservableProperty] private bool _isFiltering;

    // --- Презентация загрузки: док-панель снизу-справа / вынесенное окно ---
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloadDockVisible))]
    private DownloadProgressViewModel? _activeDownload;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloadDockVisible))]
    private bool _isDownloadPoppedOut;

    /// <summary>Мини-панель загрузки видна, пока идёт загрузка и она не вынесена в отдельное окно.</summary>
    public bool IsDownloadDockVisible => ActiveDownload is not null && !IsDownloadPoppedOut;

    // Экземпляр вынесенного окна прогресса (когда IsDownloadPoppedOut == true).
    private DownloadProgressWindow? _downloadWindow;

    #endregion

    #region Observable Properties - Sorting & Filtering & Search

    [ObservableProperty] private SortDescriptor? _selectedSort;
    [ObservableProperty] private bool _isSortDescending;

    [ObservableProperty] private string _searchText = string.Empty;

    [ObservableProperty] private bool _isSearchActive;

    /// <summary>ViewModel панели фильтров</summary>
    public FiltersPanelViewModel FiltersPanelViewModel { get; }

    /// <summary>ViewModel секции статистики</summary>
    public StatisticsInfoSectionViewModel StatisticInfoModels { get; }

    #endregion

    #region Constructors

    /// <summary>Design-time конструктор (для XAML превью)</summary>
    public MainWindowViewModel()
    {
        // Mock-данные для дизайнера
        _settingsService = null!;
        _appSettings = new AppSettings();
        _uiSettings = new UiSectionSettings();
        _pluginManager = null!;
        _fileDialogService = null!;
        _sortingService = null!;
        _filteringService = null!;
        _searchService = null!;

        _sshConnectionService = null!;
        _remoteFileService = null!;
        _propertyAccessor = new EventPropertyAccessor();
        _eventChainService = null!;
        Dialogs = null!;

        // Инициализация ViewModels
        StatisticInfoModels = new StatisticsInfoSectionViewModel();
        FiltersPanelViewModel = new FiltersPanelViewModel(ApplyAllFilters, _propertyAccessor);

        StatisticInfoModels.UpdateStatistics([
            new StatisticInfoModel(Loc.Tr("Status.Main.StatFiles"), FileCards.Count.ToString()),
            new StatisticInfoModel(Loc.Tr("Status.Main.StatAllEvents"), AllEvents.Count.ToString()),
            new StatisticInfoModel(Loc.Tr("Status.Main.StatVisibleEvents"), VisibleEvents.Count.ToString()),
            new StatisticInfoModel(Loc.Tr("Status.Main.StatFilteredEvents"), AllEvents.Count.ToString())
        ]);

        LoadSettings();
        StatusMessage = Loc.Tr("Status.Main.ReadyDesignTime");
        
        // Загрузка шаблонов отчетов
        _ = LoadReportTemplatesAsync();
    }

    /// <summary>Runtime конструктор (DI)</summary>
    public MainWindowViewModel(
        IFileDialogService fileDialogService,
        ISortingService sortingService,
        IFilteringService filteringService,
        ISearchService searchService,
        ISettingsService settingsService,
        ISshConnectionService sshConnectionService,
        IRemoteFileService remoteFileService,
        IEventPropertyAccessor propertyAccessor,
        IEventChainService eventChainService,
        IDialogService dialogService,
        IPluginManagerService pluginManager,
        Lazy<EventStoreDispatcher> storeDispatcher,
        IEventStoreCoordinator storeCoordinator,
        IParseTelemetry telemetry,
        IBackgroundTaskService backgroundTasks,
        IWindowProvider windowProvider,
        INavigationService navigation,
        IReportTemplateService reportTemplateService,
        IReportGenerationService reportGenerationService,
        IFileIngestionService ingestion,
        IToastService toasts,
        IUpdateCheckService? updateCheckService = null,
        IShortcutRegistry? shortcutRegistry = null,
        CrashReportStore? crashReportStore = null)
    {
        Logger.Info("Event(s) list(s) are clear");
        VisibleEvents.Clear();
        AllEvents.Clear();
        Logger.Debug($"VisibleEvents count: {VisibleEvents.Count}");
        Logger.Debug($"AllEvents count: {AllEvents.Count}");


        // Dependency Injection
        _fileDialogService = fileDialogService ?? throw new ArgumentNullException(nameof(fileDialogService));
        _pluginManager = pluginManager?? throw new ArgumentNullException(nameof(pluginManager));
        _sortingService = sortingService ?? throw new ArgumentNullException(nameof(sortingService));
        _filteringService = filteringService ?? throw new ArgumentNullException(nameof(filteringService));
        _searchService = searchService ?? throw new ArgumentNullException(nameof(searchService));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _appSettings = _settingsService.App;
        _uiSettings = _settingsService.Ui;

        _sshConnectionService = sshConnectionService ?? throw new ArgumentNullException(nameof(sshConnectionService));
        _remoteFileService = remoteFileService ?? throw new ArgumentNullException(nameof(remoteFileService));
        _propertyAccessor = propertyAccessor ?? throw new ArgumentNullException(nameof(propertyAccessor));
        _eventChainService = eventChainService ?? throw new ArgumentNullException(nameof(eventChainService));
        Dialogs = dialogService ?? throw new ArgumentNullException(nameof(dialogService));

        _storeDispatcher = storeDispatcher ?? throw new ArgumentNullException(nameof(storeDispatcher));
        _storeCoordinator = storeCoordinator ?? throw new ArgumentNullException(nameof(storeCoordinator));
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _backgroundTasks = backgroundTasks ?? throw new ArgumentNullException(nameof(backgroundTasks));
        _windowProvider = windowProvider ?? throw new ArgumentNullException(nameof(windowProvider));
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        _reportTemplateService = reportTemplateService ?? throw new ArgumentNullException(nameof(reportTemplateService));
        _reportGenerationService = reportGenerationService ?? throw new ArgumentNullException(nameof(reportGenerationService));
        _ingestion = ingestion ?? throw new ArgumentNullException(nameof(ingestion));
        _toasts = toasts ?? throw new ArgumentNullException(nameof(toasts));
        _updateCheckService = updateCheckService;
        _crashReportStore = crashReportStore;

        // Динамические действия «запустить отчёт» для реестра горячих клавиш. Регистрируем
        // сразу после создания коллекций (BuiltInReports/CustomReports — инициализаторы свойств):
        // отчеты появляются/исчезают — источник сам уведомляет реестр.
        shortcutRegistry?.AddSource(new ReportShortcutSource(BuiltInReports, CustomReports));


        // Инициализация ViewModels
        StatisticInfoModels = new StatisticsInfoSectionViewModel();
        FiltersPanelViewModel = new FiltersPanelViewModel(ApplyAllFilters, _propertyAccessor);

        // Регистрация пользовательских сортировок и фильтров из плагинов
        RegisterCustomSorts();
        RegisterCustomFilters();

        // Загрузка настроек
        LoadSettings();

        // С этого момента изменения секций/поиска можно сохранять
        _settingsLoaded = true;

        StatusMessage = Loc.Tr("Status.Main.Ready");
        Logger.Info("MainWindowViewModel initialized.");
        
        // Загрузка шаблонов отчетов
        _ = LoadReportTemplatesAsync();
    }

    #endregion

    #region Event Inspector

    /// <summary>
    ///     Открывает окно «Инспектор события»: выбранное событие и его цепочка жизненного цикла.
    ///     Цепочка строится из <see cref="AllEvents"/> (не зависит от текущих фильтров).
    /// </summary>
    [RelayCommand]
    private void OpenEventInspector(EventBase? evt)
    {
        if (evt is null)
            return;

        var chain = _eventChainService.BuildChain(evt, AllEvents);

        // Создание окна инкапсулировано в INavigationService — VM больше не трогает View/Window (MVVM).
        _navigation?.ShowEventInspector(evt, chain);
    }

    #endregion

    #region Initialization

    /// <summary>Загружает настройки из конфигурации</summary>
    private void LoadSettings()
    {
        // UI Visibility
        ApplyUiSectionVisibilityFromSettings();

        // Search Type
        IsClassicSearch = _appSettings.IsClassicSearch;

        IsStatisticsMode = _appSettings.StatisticsMode;
        IsInspectorMode = _appSettings.InspectorMode;

        Logger.Info("Application settings loaded.");
        StatusMessage = Loc.Tr("Status.Main.SettingsLoaded");
    }

    /// <summary>
    ///     Переносит текущее состояние видимости секций в модель настроек и сохраняет её.
    ///     Срабатывает при любом изменении секций (через меню, горячие клавиши или сброс).
    /// </summary>
    private void PersistUiSettings()
    {
        if (!_settingsLoaded || _settingsService == null)
            return;

        _uiSettings.Files = IsTraceFilesSectionVisible;
        _uiSettings.Search = IsSearchSectionVisible;
        _uiSettings.Events = IsEventsSectionVisible;
        _uiSettings.Statistics = IsStatisticsSectionVisible;
        _uiSettings.Logs = IsLogsSectionVisible;

        _settingsService.Save();
    }

    /// <summary>Подтягивает видимость секций из настроек в живые свойства окна (один источник правды).</summary>
    private void ApplyUiSectionVisibilityFromSettings()
    {
        IsTraceFilesSectionVisible = _uiSettings.Files;
        IsSearchSectionVisible = _uiSettings.Search;
        IsEventsSectionVisible = _uiSettings.Events;
        IsStatisticsSectionVisible = _uiSettings.Statistics;
        IsLogsSectionVisible = _uiSettings.Logs;
    }

    /// <summary>Сохраняет основные настройки приложения (режим поиска и т.п.).</summary>
    private void PersistAppSettings()
    {
        if (!_settingsLoaded || _settingsService == null)
            return;

        _appSettings.IsClassicSearch = IsClassicSearch;

        _settingsService.Save();
    }

    partial void OnIsTraceFilesSectionVisibleChanged(bool value) => PersistUiSettings();
    partial void OnIsSearchSectionVisibleChanged(bool value) => PersistUiSettings();
    partial void OnIsEventsSectionVisibleChanged(bool value) => PersistUiSettings();
    partial void OnIsStatisticsSectionVisibleChanged(bool value) => PersistUiSettings();
    partial void OnIsLogsSectionVisibleChanged(bool value) => PersistUiSettings();

    partial void OnIsClassicSearchChanged(bool value) => PersistAppSettings();

    /// <summary>Регистрирует сортировки из загруженных плагинов</summary>
    private void RegisterCustomSorts()
    {
        // 1. Загружаем все плагины с диска
        _pluginManager.LoadAllPlugins();

        // 2. Получаем только те плагины, которые поддерживают сортировку
        var sortPlugins = _pluginManager.GetSortPlugins();

        int loadedSortsCount = 0;

        foreach (var plugin in sortPlugins)
        {
            try
            {
                // GetSorts() — код плагина; изолируем его, чтобы исключение не роняло запуск приложения.
                foreach (var sortDescriptor in plugin.GetSorts())
                {
                    _sortingService.RegisterCustomSort(sortDescriptor);
                    loadedSortsCount++;
                }

                Logger.Info($"Loaded sorts from plugin: {plugin.Name} (v{plugin.Version})");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Plugin '{Name}' (v{Version}) failed in GetSorts() — skipped",
                    plugin.Name, plugin.Version);
            }
        }

        Logger.Info($"Total custom sorts registered from plugins: {loadedSortsCount}");
    }

    /// <summary>Регистрирует фильтры из загруженных плагинов</summary>
    private void RegisterCustomFilters()
    {
        // Плагины уже загружены с диска в RegisterCustomSorts (LoadAllPlugins), поэтому повторно
        // не сканируем — просто берём те, что поддерживают фильтрацию.
        var filterPlugins = _pluginManager.GetFilterPlugins();

        int loadedFiltersCount = 0;

        foreach (var plugin in filterPlugins)
        {
            try
            {
                // GetFilters() — код плагина; изолируем его, чтобы исключение не роняло запуск приложения.
                foreach (var filterDescriptor in plugin.GetFilters())
                {
                    _filteringService.RegisterCustomFilter(filterDescriptor);
                    loadedFiltersCount++;
                }

                Logger.Info($"Loaded filters from plugin: {plugin.Name} (v{plugin.Version})");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Plugin '{Name}' (v{Version}) failed in GetFilters() — skipped",
                    plugin.Name, plugin.Version);
            }
        }

        Logger.Info($"Total custom filters registered from plugins: {loadedFiltersCount}");
    }

    #endregion

    #region Sorting

    /// <summary>Обновляет список доступных сортировок</summary>
    private void UpdateAvailableSorts()
        => ApplyAvailableSorts(_sortingService.GetAvailableSorts(VisibleEvents));

    /// <summary>Применяет готовый список сортировок к UI (группировка + восстановление выбора).
    /// Список считается заранее (в т.ч. в фоне) — здесь только UI-операции.</summary>
    private void ApplyAvailableSorts(IReadOnlyList<SortDescriptor> sorts)
    {
        var previousSelectedId = SelectedSort?.Id;

        AvailableSortsByCategory.Clear();

        var grouped = sorts
            .GroupBy(s => s.Category)
            .OrderBy(g => g.Key);

        foreach (var group in grouped)
            AvailableSortsByCategory.Add(group);

        // Восстанавливаем выбор
        SortDescriptor? toSelect = null;

        if (previousSelectedId != null)
            toSelect = sorts.FirstOrDefault(s => s.Id == previousSelectedId);

        toSelect ??= sorts.FirstOrDefault(s => s.IsDefault) ?? sorts.FirstOrDefault();

        if (toSelect != null)
        {
            toSelect.IsSelected = true;
            SelectedSort = toSelect;
        }

        Logger.Info("Available sorts updated: {Count}", sorts.Count);
    }

    /// <summary>Применяет текущую сортировку</summary>
    private void ApplyCurrentSort()
    {
        if (SelectedSort == null)
        {
            Logger.Warn("No sort selected, skipping sorting.");
            return;
        }

        var sorted = _sortingService.ApplySort(
            VisibleEvents,
            SelectedSort.Id,
            IsSortDescending);

        VisibleEvents.ReplaceRange(sorted);

        StatusMessage = string.Format(
            Loc.Tr("Status.Main.SortedBy"),
            SelectedSort.DisplayName,
            IsSortDescending ? "desc" : "asc");

        Logger.Info(
            "Applied sort: {SortName}, descending={Descending}",
            SelectedSort.DisplayName,
            IsSortDescending);
    }

    [RelayCommand]
    private void SelectSort(SortDescriptor? descriptor)
    {
        if (descriptor == null || descriptor == SelectedSort)
            return;

        if (SelectedSort != null)
            SelectedSort.IsSelected = false;

        SelectedSort = descriptor;
        descriptor.IsSelected = true;

        Logger.Info("Sort selected: {DisplayName}", descriptor.DisplayName);
    }

    partial void OnSelectedSortChanged(SortDescriptor? value)
    {
        if (value != null && !_isBatchUpdate)
            ApplyCurrentSort();
    }

    partial void OnIsSortDescendingChanged(bool value)
    {
        if (!_isBatchUpdate)
            ApplyCurrentSort();
    }

    #endregion

    #region Filtering

    /// <summary>
    ///     Обновляет доступные фильтры на основе ТЕКУЩИХ (отфильтрованных) событий
    /// </summary>
    private void UpdateAvailableFilters()
    {
        // Передаём VisibleEvents вместо AllEvents!
        // Это позволяет показывать фильтры только для видимого типа события
        var events = VisibleEvents.ToList();
        var filters = _filteringService.GetAvailableFilters(events);

        // Счётчики/значения в reuse-пути GetAvailableFilters больше не считаются — считаем и применяем
        // здесь (синхронно; этот путь используют разовые вызовы вроде «закрыть все файлы»).
        _filteringService.ApplyFilterValues(filters, _filteringService.ScanFilterValues(events, filters));

        FiltersPanelViewModel.LoadFilters(filters);

        StatusMessage = string.Format(Loc.Tr("Status.Main.AvailableFilters"), filters.Count);
        Logger.Info("Available filters updated: {Count}", filters.Count);
    }

    /// <summary>
    ///     Применяет все активные фильтры и обновляет UI
    /// </summary>
    // Защита от наложения: если фильтрация уже идёт, помечаем «надо перезапустить» и выходим —
    // текущий прогон по завершении сам перезапустится с актуальными настройками.
    private bool _filterRunning;
    private bool _filterRerunRequested;

    /// <summary>
    /// Точка входа для UI-колбэков (тумблеры фильтров, поиск, сортировка). Запускает асинхронный
    /// пересчёт, не блокируя вызывающего.
    /// </summary>
    private void ApplyAllFilters() => _ = ApplyAllFiltersAsync();

    /// <summary>
    /// Пересчитывает фильтры/поиск/сортировку. Тяжёлый O(N)-расчёт (включая сканы значений/счётчиков)
    /// выполняется в фоновом потоке, UI остаётся отзывчивым (крутится индикатор <see cref="IsFiltering"/>);
    /// применение результатов к привязанным коллекциям — на UI-потоке.
    /// </summary>
    private async Task ApplyAllFiltersAsync()
    {
        if (_filterRunning)
        {
            _filterRerunRequested = true;
            return;
        }

        _filterRunning = true;
        IsFiltering = true;
        try
        {
            do
            {
                _filterRerunRequested = false;
                await RunFilterPipelineAsync();
            }
            while (_filterRerunRequested);
        }
        finally
        {
            IsFiltering = false;
            _filterRunning = false;
        }
    }

    private async Task RunFilterPipelineAsync()
    {
        _isBatchUpdate = true;
        try
        {
            StatusMessage = Loc.Tr("Status.Main.BuildingFilters");

            // Снимок на UI-потоке (дальше читаем в фоне). Именно КОПИЯ, а не живая ссылка:
            // пока фоновый Task.Run перечисляет события, UI-поток может параллельно мутировать
            // AllEvents (загрузка/закрытие файлов) → иначе гонка «коллекция изменена во время
            // перечисления» (ср. PersistToStore, где для той же цели берётся снимок).
            var allEvents = AllEvents.ToList();

            // Длительности сессий/подключений — по ОБЩЕМУ списку всех загруженных файлов: пара attach/detach
            // может лежать в разных файлах. Считаем в фоне на снимке, не трогая события (их читает UI), а
            // записываем здесь, на UI-потоке, ДО сортировки — сортировка по длительности видит новые значения.
            if (_durationsDirty)
            {
                _durationsDirty = false;
                var durations = await Task.Run(() => DurationPostProcessor.Compute(allEvents));
                DurationPostProcessor.Assign(durations);
            }

            var searchActive = IsSearchActive && !string.IsNullOrWhiteSpace(SearchText);
            var searchText = SearchText;
            var searchMode = IsClassicSearch ? SearchType.Classic : SearchType.Regex;
            var filterSnapshot = FiltersPanelViewModel.AvailableFilters.ToList();
            var sortId = SelectedSort?.Id;
            var sortDescending = IsSortDescending;

            var sw = Stopwatch.StartNew();

            // Тяжёлый расчёт в фоне — UI не блокируется.
            var result = await Task.Run(() =>
            {
                IEnumerable<EventBase> query = allEvents;

                if (searchActive)
                    query = _searchService.Search(query, searchText, searchMode).ToList();

                query = _filteringService.ApplyFilters(query, filterSnapshot);
                var list = query.ToList();

                if (sortId != null)
                    list = _sortingService.ApplySort(list, sortId, sortDescending).ToList();

                // Структура фильтров/сортировок + O(N)-скан значений и счётчиков — тоже в фоне.
                var filters = _filteringService.GetAvailableFilters(list);
                var valueScan = _filteringService.ScanFilterValues(list, filters);
                var sorts = _sortingService.GetAvailableSorts(list);

                return (list, filters, valueScan, sorts);
            });

            Logger.Info("Filter pipeline computed in {Elapsed}ms, resulting in: {Count} events",
                sw.ElapsedMilliseconds, result.list.Count);

            // Применение на UI-потоке (продолжение после await возвращается в UI-контекст).
            VisibleEvents.ReplaceRange(result.list);

            // Значения/счётчики применяем ДО LoadFilters, чтобы подписки в LoadFilters охватили
            // новые значения.
            _filteringService.ApplyFilterValues(result.filters, result.valueScan);
            FiltersPanelViewModel.LoadFilters(result.filters);

            ApplyAvailableSorts(result.sorts);
            UpdateStatistics();

            var statusParts = new List<string>();
            if (IsSearchActive)
                statusParts.Add(string.Format(Loc.Tr("Status.Main.SearchLabel"), SearchText));
            statusParts.Add(string.Format(Loc.Tr("Status.Main.EventsCount"), result.list.Count, AllEvents.Count));
            StatusMessage = string.Join(" • ", statusParts);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error applying filters");
            var msg = string.Format(Loc.Tr("Status.Main.FilteringError"), ex.Message);
            StatusMessage = msg;
            _toasts?.Error(msg);
        }
        finally
        {
            _isBatchUpdate = false;
        }
    }

    #endregion

    #region Report Generation
    
    /// <summary>
    ///     Создаёт метаданные для генерации отчёта
    /// </summary>
    /// <param name="preparedEvents">События, подготовленные для отчёта</param>
    /// <returns>Метаданные отчёта</returns>
    public ReportMetadata CreateReportMetadata(IReadOnlyList<EventBase> preparedEvents)
    {
        return new ReportMetadata
        {
            Events = preparedEvents,
            Files = FileCards.Select(c => c.FileInfo).ToList(),
            TotalEventsCount = AllEvents.Count,
            ActiveFilters = GetActiveFiltersDescription(),
            ActiveSort = GetActiveSortDescription(),
            GeneratedAt = DateTime.Now,
            ApplicationVersion = Core.AppVersion.Current
        };
    }

    /// <summary>
    ///     Получает описание активных фильтров
    /// </summary>
    private string? GetActiveFiltersDescription()
    {
        var activeFilters = FiltersPanelViewModel.AvailableFilters
            .Where(f => f.IsActive)
            .Select(f => f.DisplayName)
            .ToList();

        if (activeFilters.Count == 0)
            return null;

        return string.Join(", ", activeFilters);
    }

    /// <summary>
    ///     Получает описание активной сортировки
    /// </summary>
    private string? GetActiveSortDescription()
    {
        if (SelectedSort == null)
            return null;

        var direction = IsSortDescending ? "DESC" : "ASC";
        return $"{SelectedSort.DisplayName} ({direction})";
    }

    /// <summary>
    /// Загружает списки шаблонов отчетов из сервиса в UI
    /// </summary>
    private async Task LoadReportTemplatesAsync()
    {
        try
        {
            var templateService = _reportTemplateService;
            if (templateService == null) return;

            // 1. Загрузка встроенных отчетов
            var builtIn = templateService.GetBuiltInTemplates();
            BuiltInReports.Clear();
            foreach (var template in builtIn)
            {
                BuiltInReports.Add(template);
            }

            // 2. Загрузка пользовательских отчетов
            await RefreshCustomReportsAsync();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to load report templates for the menu.");
        }
    }

    /// <summary>
    /// Обновляет только пользовательские отчеты (удобно вызывать после создания/импорта)
    /// </summary>
    private async Task RefreshCustomReportsAsync()
    {
        var templateService = _reportTemplateService;
        if (templateService == null) return;

        var custom = await templateService.GetCustomTemplatesAsync();
        
        await Dispatcher.UIThread.InvokeAsync(() => 
        {
            CustomReports.Clear();
            foreach (var template in custom)
            {
                CustomReports.Add(template);
            }
        });
    }
    

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private async Task GenerateQuickReportAsync(string templateId, CancellationToken cancellationToken)
    {
        try
        {
            IsReportGenerating = true;
            using var bg = _backgroundTasks?.Begin("report", Loc.Tr("Background.GeneratingReport"));
            StatusMessage = Loc.Tr("Status.Main.GeneratingReport");
            Logger.Info("Quick report requested: {TemplateId}", templateId);

            // Получаем сервисы
            var templateService = _reportTemplateService;
            var generationService = _reportGenerationService;

            if (templateService == null || generationService == null)
            {
                StatusMessage = Loc.Tr("Status.Main.ReportServicesNotAvailable");
                Logger.Error("Report services not registered in DI");
                _toasts?.Error(Loc.Tr("Toast.Report.Failed"), Loc.Tr("Status.Main.ReportServicesNotAvailable"));
                return;
            }

            // Загружаем шаблон
            var template = await templateService.GetTemplateByIdAsync(templateId);
            if (template == null)
            {
                StatusMessage = string.Format(Loc.Tr("Status.Main.TemplateNotFound"), templateId);
                Logger.Warn("Template not found: {TemplateId}", templateId);
                _toasts?.Warning(Loc.Tr("Toast.Report.Failed"), string.Format(Loc.Tr("Status.Main.TemplateNotFound"), templateId));
                return;
            }

            // Подготавливаем события для отчёта (сортировку применит сам сервис по шаблону)
            var preparedEvents = generationService.PrepareEventsForReport(
                VisibleEvents,
                template);

            if (preparedEvents.Count == 0)
            {
                StatusMessage = Loc.Tr("Status.Main.NoEventsForReport");
                Logger.Warn("No events match report criteria");
                _toasts?.Warning(Loc.Tr("Toast.Report.NoEvents"), Loc.Tr("Toast.Report.NoEvents.Hint"));
                return;
            }

            // Создаём метаданные
            var metadata = CreateReportMetadata(preparedEvents);

            // Генерируем отчёт
            var generatedReport = await generationService.GenerateReportAsync(
                template,
                metadata,
                template.DefaultFormat,
                null,
                cancellationToken);

            StatusMessage = string.Format(Loc.Tr("Status.Main.ReportGenerated"), generatedReport.FilePath);
            Logger.Info("Report generated successfully: {Path}", generatedReport.FilePath);

            // Показываем уведомление с предложением открыть
            await ShowReportGeneratedNotificationAsync(generatedReport);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.Tr("Status.Main.ReportGenerationCancelled");
            Logger.Info("Report generation cancelled by user");
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Loc.Tr("Status.Main.ReportGenerationError"), ex.Message);
            Logger.Error(ex, "Error generating report");
            _toasts?.Error(Loc.Tr("Toast.Report.Failed"), ex.Message);
        }
        finally
        {
            IsReportGenerating = false;
        }
    }

    /// <summary>
    /// Открывает единый редактор отчётов: создание нового шаблона (editTemplateId == null) или
    /// редактирование существующего (подтягивает его параметры). Возвращает сохранённый шаблон или null.
    /// </summary>
    private async Task<ReportTemplate?> OpenReportEditorAsync(string? editTemplateId)
    {
        if (_navigation is null)
        {
            StatusMessage = Loc.Tr("Status.Main.ReportServicesNotAvailable");
            return null;
        }

        // Для редактирования нужны события сессии: по ним восстанавливаются доступные поля/фильтры/
        // сортировки, к которым привязывается загружаемый шаблон (иначе маппинг ничего не найдёт).
        if (editTemplateId != null && VisibleEvents.Count == 0)
        {
            var msg = Loc.Tr("Status.Main.LoadTraceBeforeEdit");
            StatusMessage = msg;
            _toasts?.Warning(msg);
            return null;
        }

        // VM дизайнера резолвится из DI навигатором; настраиваем его здесь (в т.ч. async-загрузка шаблона).
        var result = await _navigation.ShowDialogAsync<ReportDesignerViewModel, ReportTemplate?>(async designerViewModel =>
        {
            designerViewModel.SetSessionContext(new ReportDesignSessionContext
            {
                SourceEvents = VisibleEvents.ToList(),
                Files = FileCards.Select(c => c.FileInfo).ToList(),
                TotalEventsCount = AllEvents.Count
            });

            if (VisibleEvents.Count > 0)
            {
                designerViewModel.LoadAvailableFields(VisibleEvents);
                designerViewModel.LoadAvailableFilters(VisibleEvents);
                designerViewModel.LoadAvailableSorts(VisibleEvents);
            }

            // Для редактирования подтягиваем параметры существующего шаблона.
            if (editTemplateId != null)
                await designerViewModel.LoadTemplateAsync(editTemplateId);

            designerViewModel.MarkPreviewDirty();
        });

        if (result != null)
        {
            StatusMessage = editTemplateId == null
                ? string.Format(Loc.Tr("Status.Main.TemplateCreated"), result.Name)
                : string.Format(Loc.Tr("Status.Main.TemplateUpdated"), result.Name);
            Logger.Info("Report template saved: {Name}", result.Name);

            await RefreshCustomReportsAsync();
        }

        return result;
    }

    /// <summary>Открывает встроенное окно управления кастомными шаблонами отчётов.</summary>
    [RelayCommand]
    private async Task OpenManageTemplatesAsync()
    {
        if (Dialogs.CurrentDialog != null) return; // не открывать поверх уже открытого модала (напр. из нативного меню macOS)
        if (_navigation is null)
        {
            StatusMessage = Loc.Tr("Status.Main.ReportServicesNotAvailable");
            return;
        }

        // Ссылка на VM и обработчики захватываются в configure, чтобы отписаться в finally после показа.
        ManageTemplatesViewModel? bound = null;
        EventHandler<string>? onEdit = null;
        EventHandler? onCreate = null;

        try
        {
            await _navigation.ShowDialogAsync<ManageTemplatesViewModel, object>(async vm =>
            {
                bound = vm;
                await vm.LoadAsync();

                // Create/Edit требуют сессии событий и окна редактора. Это async void обработчики
                // событий: их исключения НЕ ловит внешний try — оборачиваем каждый сами, иначе
                // исключение из OpenReportEditorAsync/LoadAsync роняет всё приложение.
                onEdit = async (_, id) =>
                {
                    try
                    {
                        await OpenReportEditorAsync(id);
                        await vm.LoadAsync();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, "Error handling template edit request");
                        StatusMessage = string.Format(Loc.Tr("Status.Main.Error"), ex.Message);
                    }
                };

                onCreate = async (_, __) =>
                {
                    try
                    {
                        await OpenReportEditorAsync(null);
                        await vm.LoadAsync();
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, "Error handling template create request");
                        StatusMessage = string.Format(Loc.Tr("Status.Main.Error"), ex.Message);
                    }
                };

                vm.EditRequested += onEdit;
                vm.CreateRequested += onCreate;
            });
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error opening manage templates");
            StatusMessage = string.Format(Loc.Tr("Status.Main.Error"), ex.Message);
        }
        finally
        {
            if (bound is not null)
            {
                if (onEdit is not null) bound.EditRequested -= onEdit;
                if (onCreate is not null) bound.CreateRequested -= onCreate;
            }

            await RefreshCustomReportsAsync();
        }
    }

    [RelayCommand]
    private async Task OpenRecentReportsAsync(CancellationToken cancellationToken)
    {
        if (Dialogs.CurrentDialog != null) return; // не открывать поверх уже открытого модала
        try
        {
            if (_navigation is null)
                return;

            // VM резолвится из DI навигатором (получает IReportHistoryStore); список грузим до показа.
            await _navigation.ShowDialogAsync<ReportHistoryViewModel, object>(
                vm => vm.LoadReportsCommand.ExecuteAsync(null));
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error opening recent reports");
            StatusMessage = string.Format(Loc.Tr("Status.Main.Error"), ex.Message);
        }
    }

    private async Task ShowReportGeneratedNotificationAsync(GeneratedReport report)
    {
        // Здесь можно показать диалог с кнопками "Open" и "Open Folder"
        // Пока просто логируем
        Logger.Info("Report ready: {Path} ({Size} bytes)", report.FilePath, report.FileSize);

        // Тост об успехе (авто-скрытие). Показываем имя файла — путь целиком есть в статус-строке/логе.
        _toasts?.Success(Loc.Tr("Toast.Report.Generated"), System.IO.Path.GetFileName(report.FilePath));

        // Можно автоматически открыть файл
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = report.FilePath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to open report file");
        }
    }

    #endregion

    #region Search

    /// <summary>
    ///     Выполняет поиск (вызывается кнопкой)
    /// </summary>
    [RelayCommand]
    private void ExecuteSearch()
    {
        IsSearchActive = !string.IsNullOrWhiteSpace(SearchText);

        if (!IsSearchActive)
        {
            StatusMessage = Loc.Tr("Status.Main.SearchQueryEmpty");
            Logger.Warn("Attempted search with empty query");
        }

        // Применяем фильтры + поиск
        ApplyAllFilters();
    }

    [RelayCommand]
    private void ChangeSearchType()
    {
        IsClassicSearch = !IsClassicSearch;
    }

    /// <summary>Устанавливает режим отображения списка событий (Компакт/Полный).</summary>
    [RelayCommand]
    private void SetEventCardViewMode(EventCardViewMode mode)
    {
        EventCardViewMode = mode;
    }

    /// <summary>
    ///     Сбрасывает поиск
    /// </summary>
    [RelayCommand]
    private void ClearSearch()
    {
        SearchText = string.Empty;
        IsSearchActive = false;
        ApplyAllFilters();

        StatusMessage = Loc.Tr("Status.Main.SearchReset");
        Logger.Info("Search reset");
    }

    #endregion

    #region File Operations

    private bool CanOpenFile()
    {
        return !IsFileLoading && !IsReportGenerating;
    }

    /// <summary>Открывает диалог выбора файлов и грузит выбранное локальным конвейером.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private Task OpenLocalFileAsync(CancellationToken cancellationToken) =>
        RunLocalLoadAsync(_ => _fileDialogService.PickTraceFilesAsync(), cancellationToken);

    /// <summary>
    /// Публичный вход для перетаскивания файлов в окно (drag-and-drop). Уважает тот же гвард, что и
    /// меню (<see cref="CanOpenFile"/>): drop во время активной загрузки/генерации отчёта игнорируется
    /// со статусом. Дальше — тот же конвейер, что и у выбора через диалог (дедуп, кэш переоткрытия, парсинг).
    /// </summary>
    public async Task LoadDroppedFilesAsync(IReadOnlyList<IStorageFile> files)
    {
        if (!CanOpenFile())
        {
            var msg = Loc.Tr("Status.Main.BusyLoading");
            StatusMessage = msg;
            _toasts?.Warning(msg);
            return;
        }

        if (files.Count == 0)
            return;

        // Перетаскивание не проходит через фильтр диалога выбора, поэтому фильтруем сами: берём только
        // трейс-файлы (.log/.txt), иначе случайно брошенные png/jpg/dmg и т.п. добавлялись бы пустыми
        // карточками (имя+размер есть, событий нет). Через меню «Все файлы» произвольное расширение по-прежнему доступно.
        var accepted = files.Where(IsTraceFile).ToList();

        if (accepted.Count == 0)
        {
            var msg = Loc.Tr("Status.Main.NoTraceFilesDropped");
            StatusMessage = msg;
            _toasts?.Warning(msg);
            return;
        }

        if (accepted.Count < files.Count)
            Logger.Info("Drag-and-drop: {Skipped} non-trace file(s) skipped", files.Count - accepted.Count);

        await RunLocalLoadAsync(_ => Task.FromResult((IReadOnlyList<IStorageFile>)accepted), CancellationToken.None);
    }

    /// <summary>Трейс-файл по расширению (.log/.txt) — тот же набор, что и фильтр «Trace Logs» в диалоге выбора.</summary>
    private static bool IsTraceFile(IStorageFile file)
    {
        var ext = Path.GetExtension(file.Name);
        return ext.Equals(".log", StringComparison.OrdinalIgnoreCase)
               || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Общий конвейер локальной загрузки: выставляет <see cref="IsFileLoading"/>, готовит отменяемый
    /// токен и прогоняет полученные файлы через <see cref="ProcessSelectedFilesAsync"/>. Источник файлов
    /// (диалог выбора или drag-and-drop) передаётся через <paramref name="acquire"/>.
    /// </summary>
    private async Task RunLocalLoadAsync(
        Func<CancellationToken, Task<IReadOnlyList<IStorageFile>>> acquire,
        CancellationToken cancellationToken)
    {
        IsFileLoading = true;
        OpenLocalFileCommand.NotifyCanExecuteChanged();

        CancellationTokenSource? cts = null;

        try
        {
            cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _loadingCts = cts;
            // _loadingCts уже ненулевой — переоценить CanCancelLoading, иначе пункт «Отмена» так и останется disabled.
            CancelLoadingCommand.NotifyCanExecuteChanged();

            var files = await acquire(cts.Token);

            if (files.Count == 0)
            {
                StatusMessage = Loc.Tr("Status.Main.NoFilesSelected");
                return;
            }

            // Фоновое уведомление (мини-панель внизу справа) на всё время обработки/разбора,
            // независимо от видимости секции Logs.
            using (_backgroundTasks?.Begin("local-load", Loc.Tr("Background.Loading")))
                await ProcessSelectedFilesAsync(files, cts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.Tr("Status.Main.FileLoadingCancelled");
            Logger.Info("File loading cancelled by user.");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error loading files");
            var msg = string.Format(Loc.Tr("Status.Main.LoadingError"), ex.Message);
            StatusMessage = msg;
            _toasts?.Error(msg);
        }
        finally
        {
            if (cts != null)
            {
                _loadingCts = null;
                cts.Dispose();
            }

            IsFileLoading = false;
            LoadProgress = 0;
            OpenLocalFileCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanCancelLoading()
    {
        return IsFileLoading && _loadingCts != null;
    }

    /// <summary>Отменяет текущую загрузку</summary>
    [RelayCommand(CanExecute = nameof(CanCancelLoading))]
    private void CancelLoading()
    {
        _loadingCts?.Cancel();
        Logger.Info("Loading cancellation requested.");
    }

    /// <summary>Обрабатывает выбранные файлы</summary>
    private async Task ProcessSelectedFilesAsync(
        IReadOnlyList<IStorageFile> files,
        CancellationToken cancellationToken)
    {
        var addedCount = 0;
        var duplicateCount = 0;
        var skippedInBatch = 0;
        LoadProgress = 0;

        try
        {
            _isBatchUpdate = true;

            for (var i = 0; i < files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var file = files[i];
                var path = file.Path.LocalPath;

                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    Logger.Warn("File not found: {Path}", path);
                    continue;
                }

                StatusMessage = string.Format(Loc.Tr("Status.Main.ProcessingFileProgress"), i + 1, files.Count, Path.GetFileName(path));
                LoadProgress = (double)(i + 1) / files.Count * 100;

                var fileHash = await _ingestion!.ComputeHashAsync(path, cancellationToken);

                if (IsDuplicate(fileHash))
                {
                    duplicateCount++;
                    Logger.Warn("Duplicate file skipped: {FilePath}", path);
                    continue;
                }

                var fileInfo = new FileInfo(path);

                // Кэш переоткрытия: если файл с этим хэшем уже в хранилище — читаем события с диска
                // вместо повторного парсинга (мгновенное переоткрытие / восстановление после падения).
                var traceModel = _storeCoordinator is { IsEnabled: true } && await _storeCoordinator.ContainsAsync(fileHash)
                    ? await LoadFromStoreAsync(fileInfo, fileHash, cancellationToken)
                    : await ParseFileAsync(fileInfo, fileHash, cancellationToken);

                var cardName = traceModel.FileName;
                skippedInBatch += traceModel.SkippedBlocks ?? 0;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var sw = Stopwatch.StartNew();
                    FileCards.Add(CreateFileCardViewModel(traceModel));
                    sw.Stop();
                    Telemetry?.AddUi(cardName, sw.ElapsedMilliseconds);
                });

                addedCount++;
            }
        }
        finally
        {
            _isBatchUpdate = false;
        }

        // После загрузки всех файлов — ОДНО обновление
        if (addedCount > 0)
        {
            var finalizeSw = Stopwatch.StartNew();
            ApplyAllFilters(); // ← Применяет фильтры + обновляет сортировки + статистику
            finalizeSw.Stop();
            Telemetry?.AddFinalize(finalizeSw.ElapsedMilliseconds);
        }

        var addStatus = BuildFileAddingStatusMessage(addedCount, duplicateCount);
        StatusMessage = addStatus;
        ShowLoadFeedbackToast(addedCount, skippedInBatch, addStatus);
    }

    /// <summary>
    /// Единый фидбек «файлы загружены»: зелёный тост успеха, а при пропущенных блоках парсинга —
    /// warning-тост ВМЕСТО него (советник: warning заменяет, а не дополняет success), с кнопкой
    /// «открыть лог» для деталей. Счётчик пропущенных блоков персистится в сторе, поэтому
    /// кэш-файлы тоже попадают в сумму (восстановленным значением, не нулём).
    /// </summary>
    private void ShowLoadFeedbackToast(int addedCount, int skippedTotal, string successStatus)
    {
        if (addedCount <= 0)
            return;

        if (skippedTotal > 0)
        {
            _toasts?.Warning(
                Loc.Tr("Toast.Main.ParseWarnings"),
                string.Format(Loc.Tr("Toast.Main.ParseWarnings.Hint"), skippedTotal),
                Loc.Tr("Toast.Main.OpenLog"),
                OpenAppLog);
            Logger.Warn(
                "Load finished with skipped blocks: {Skipped} block(s) across {Added} file(s)",
                skippedTotal, addedCount);
        }
        else
        {
            _toasts?.Success(successStatus);
        }
    }

    /// <summary>Открывает текущий app-лог в нативном редакторе (кнопка warning-тоста).</summary>
    private void OpenAppLog()
    {
        _ = _fileDialogService.OpenInTextEditorAsync(LogConfiguration.CurrentAppLogFile);
    }

    /// <summary>Парсит один файл</summary>
    private async Task<TraceFileInfoModel> ParseFileAsync(
        FileInfo fileInfo,
        string fileHash,
        CancellationToken cancellationToken,
        ParseSource source = ParseSource.LocalParse)
    {
        StatusMessage = string.Format(Loc.Tr("Status.Main.Parsing"), fileInfo.Name);

        Logger.Info("Streaming parse started: {FileName}", fileInfo.Name);

        // Разбор+границы времени — в сервисе приёма (CPU-работа уводится с UI-потока внутри него).
        var parsed = await _ingestion!.ParseAsync(fileInfo.FullName, cancellationToken);
        var events = parsed.Events as List<EventBase> ?? parsed.Events.ToList();

        _eventsByFileHash[fileHash] = events;

        var ingestSw = Stopwatch.StartNew();
        AllEvents.AddRange(events);
        ingestSw.Stop();
        _durationsDirty = true;

        // Пропущенные блоки (Severity ≥ Warning) — термин и семантика в GLOSSARY.md.
        var skippedBlocks = parsed.Warnings.Count(w => w.Severity >= WarningSeverity.Warning);
        Telemetry?.RecordProduce(fileInfo.Name, parsed.ParseMs, events.Count, fileInfo.Length, source, fromCache: false, skippedBlocks);
        Telemetry?.AddUi(fileInfo.Name, ingestSw.ElapsedMilliseconds);

        Logger.Info(
            "Streaming parse completed: {FileName}, events: {Count}",
            fileInfo.Name,
            events.Count);

        var model = new TraceFileInfoModel(
            fileInfo.Name,
            fileInfo.FullName,
            fileInfo.Length,
            parsed.StartTrace,
            parsed.EndTrace,
            events.Count,
            fileHash,
            skippedBlocks);

        // Хранилище: ставим запись в фоновую очередь (за флагом StorageMode) и сразу идём дальше —
        // диск не на критическом пути парсинга/отображения. WriteFile заменяет данные по хэшу (reparse ок).
        // Хранилище: ставим запись в фоновую очередь (за флагом StorageMode) и сразу идём дальше.
        _storeCoordinator?.Persist(model, events);

        return model;
    }

    /// <summary>Сбор таймингов конвейера (для окна «Статистика парсера»). Всегда доступен, накладные копеечные.</summary>
    private IParseTelemetry? Telemetry => _telemetry;

    private readonly IBackgroundTaskService? _backgroundTasks;

    /// <summary>Реестр видимых фоновых задач (мини-панель «идёт фоновая работа»). Биндится панелью.</summary>
    public IBackgroundTaskService? BackgroundTasks => _backgroundTasks;

    private readonly IToastService? _toasts;

    /// <summary>Тост-уведомления снизу-справа (успех/предупреждение/ошибка). Биндится панелью ToastHost.</summary>
    public IToastService? Toasts => _toasts;

    /// <summary>
    /// Читает события файла из хранилища и заполняет рабочий набор — зеркально <see cref="ParseFileAsync"/>,
    /// но без парсинга и без повторной записи в стор. Диапазон времени берём из первого/последнего события
    /// (порядок записи = порядок разбора).
    /// </summary>
    private async Task<TraceFileInfoModel> LoadFromStoreAsync(FileInfo fileInfo, string fileHash, CancellationToken cancellationToken)
    {
        StatusMessage = string.Format(Loc.Tr("Status.Main.LoadingFromStore"), fileInfo.Name);
        Logger.Info("Loading from store (cache hit): {FileName}", fileInfo.Name);

        var readSw = Stopwatch.StartNew();
        var restored = _storeCoordinator is null
            ? (IReadOnlyList<EventBase>)[]
            : await _storeCoordinator.ReadFileAsync(fileHash, cancellationToken);
        readSw.Stop();

        // Метаданные из манифеста стора: счётчик пропущенных блоков персистится при записи
        // (files.skipped_blocks) и теперь доезжает до карточки восстановленного файла.
        var stored = _storeCoordinator is null ? null : await _storeCoordinator.TryGetFileInfoAsync(fileHash);
        var storedSkipped = stored?.SkippedBlocks;

        var events = restored as List<EventBase> ?? restored.ToList();

        _eventsByFileHash[fileHash] = events;

        var ingestSw = Stopwatch.StartNew();
        AllEvents.AddRange(events);
        ingestSw.Stop();
        _durationsDirty = true;

        // Кэш-файл: в таблице статистики всё равно «—» (FromCache — разбор не выполнялся),
        // но суммарный skipped берём сохранённый, а не ноль.
        Telemetry?.RecordProduce(fileInfo.Name, readSw.ElapsedMilliseconds, events.Count, fileInfo.Length, ParseSource.StoreCache, fromCache: true, skippedBlocks: storedSkipped ?? 0);
        Telemetry?.AddUi(fileInfo.Name, ingestSw.ElapsedMilliseconds);

        var startTrace = events.Count > 0 ? events[0].Timestamp : DateTime.MinValue;
        var endTrace = events.Count > 0 ? events[^1].Timestamp : DateTime.MinValue;

        Logger.Info("Loaded {Count} event(s) from store: {FileName}", events.Count, fileInfo.Name);

        return new TraceFileInfoModel(
            fileInfo.Name,
            fileInfo.FullName,
            fileInfo.Length,
            startTrace,
            endTrace,
            events.Count,
            fileHash,
            storedSkipped);
    }

    /// <summary>
    /// Отложенное обслуживание хранилища на старте (делегирует координатору). Вызывается из
    /// <c>MainWindow</c> после стартовых промптов.
    /// </summary>
    public Task RunPendingStorageMaintenanceAsync()
        => _storeCoordinator?.RunPendingMaintenanceAsync() ?? Task.CompletedTask;

    private async Task<bool> OpenFileInStorageAsync(FileCardViewModel card)
    {
        return await _fileDialogService.RevealInFileManagerAsync(card.FileInfo.FilePath);
    }

    /// <summary>Удаляет файл и его события</summary>
    private Task RemoveTraceFileAsync(FileCardViewModel card)
    {
        try
        {
            _isBatchUpdate = true;

            RemoveFileEvents(card.FileInfo.FileHash);
            FileCards.Remove(card);

            StatusMessage = string.Format(Loc.Tr("Status.Main.FileRemoved"), card.FileInfo.FileName);
            Logger.Info("File removed: {FileName}", card.FileInfo.FileName);
        }
        finally
        {
            _isBatchUpdate = false;
        }

        ApplyAllFilters();

        return Task.CompletedTask;
    }

    /// <summary>
    ///     ⚡ ОПТИМИЗИРОВАННОЕ удаление событий файла БЕЗ утечек памяти
    /// </summary>
    private void RemoveFileEvents(string fileHash, bool removeFromStore = true)
    {
        if (!_eventsByFileHash.TryGetValue(fileHash, out var eventsToRemove))
            return;

        // Зеркало сессии: убираем файл из хранилища (кроме внутреннего reparse, который тут же перезапишет).
        if (removeFromStore)
            _storeCoordinator?.RemoveIfSession([fileHash]);

        var sw = Stopwatch.StartNew();

        // ✅ Создаём HashSet для O(1) поиска
        var eventsSet = new HashSet<EventBase>(eventsToRemove);

        // ✅ ИСПРАВЛЕНИЕ УТЕЧКИ: Используем RemoveAll вместо создания нового списка
        // RemoveAll модифицирует существующий список, не создавая копию
        var removedCount = AllEvents.RemoveAll(e => eventsSet.Contains(e));
        _durationsDirty = true;

        Logger.Info(
            "Removed {Count} events from AllEvents in {Elapsed}ms (optimized, no memory leak)",
            removedCount,
            sw.ElapsedMilliseconds);

        // ✅ Очищаем словарь И список событий для GC
        _eventsByFileHash.Remove(fileHash);
        eventsToRemove.Clear(); // Освобождаем память
        eventsSet.Clear(); // Освобождаем HashSet

        Logger.Info("Total removal time: {Elapsed}ms, removed {Count} events", sw.ElapsedMilliseconds, removedCount);
        // Ручной GC.Collect убран: рантайм соберёт освободившиеся события сам; принудительный вызов
        // мешает адаптивному планировщику GC и добавляет паузы без реального выигрыша.
    }

    /// <summary>
    ///     ⚡ ОПТИМИЗИРОВАННОЕ удаление НЕСКОЛЬКИХ файлов БЕЗ утечек памяти
    /// </summary>
    private void RemoveMultipleFileEvents(IEnumerable<string> fileHashes)
    {
        var hashList = fileHashes.ToList();

        if (hashList.Count == 0)
            return;

        // Зеркало сессии: убираем закрытые файлы и из хранилища.
        _storeCoordinator?.RemoveIfSession(hashList);

        var sw = Stopwatch.StartNew();

        // ✅ Собираем ВСЕ события для удаления в один HashSet
        var allEventsToRemove = new HashSet<EventBase>();

        foreach (var hash in hashList)
            if (_eventsByFileHash.TryGetValue(hash, out var events))
            {
                foreach (var evt in events)
                    allEventsToRemove.Add(evt);

                // ✅ Очищаем список перед удалением из словаря
                events.Clear();
                _eventsByFileHash.Remove(hash);
            }

        // ✅ ИСПРАВЛЕНИЕ УТЕЧКИ: Используем RemoveAll
        var removedCount = AllEvents.RemoveAll(e => allEventsToRemove.Contains(e));
        _durationsDirty = true;

        Logger.Info(
            "Removed {Count} events from {FileCount} files in {Elapsed}ms (batch optimized, no leak)",
            removedCount,
            hashList.Count,
            sw.ElapsedMilliseconds);

        // ✅ Очищаем HashSet
        allEventsToRemove.Clear();
        // Ручной GC.Collect убран (см. RemoveFileEvents): память освободится без принудительной сборки.
    }

    private bool IsDuplicate(string fileHash)
    {
        return FileCards.Any(f =>
            string.Equals(f.FileInfo.FileHash, fileHash, StringComparison.OrdinalIgnoreCase));
    }

    private FileCardViewModel CreateFileCardViewModel(TraceFileInfoModel fileInfo)
    {
        return new FileCardViewModel(fileInfo, RemoveTraceFileAsync, OpenFileInStorageAsync);
    }

    #endregion

    #region Remote File Operation

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private async Task OpenRemoteFileAsync(CancellationToken cancellationToken)
    {
        if (Dialogs.CurrentDialog != null) return; // не открывать поверх уже открытого модала
        IsFileLoading = true;
        OpenRemoteFileCommand.NotifyCanExecuteChanged();
        OpenLocalFileCommand.NotifyCanExecuteChanged();

        CancellationTokenSource? cts = null;
        string? downloadDirectory = null;
        var deleteLocalFilesAfterProcessing = false;

        try
        {
            cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _loadingCts = cts;
            // _loadingCts уже ненулевой — переоценить CanCancelLoading, иначе пункт «Отмена» так и останется disabled.
            CancelLoadingCommand.NotifyCanExecuteChanged();

            // Показываем диалог подключения как встроенный оверлей внутри главного окна
            var connectionResult = _navigation is not null &&
                await _navigation.ShowDialogAsync<RemoteConnectionDialogViewModel, bool>();

            if (!connectionResult)
            {
                StatusMessage = Loc.Tr("Status.Main.ConnectionCancelled");
                return;
            }

            var settings = _sshConnectionService.CurrentSettings;
            if (settings == null)
            {
                var noSettingsMsg = Loc.Tr("Status.Main.NoConnectionSettings");
                StatusMessage = noSettingsMsg;
                _toasts?.Warning(noSettingsMsg);
                return;
            }

            StatusMessage = Loc.Tr("Status.Main.FetchingFileList");
            Logger.Info("Fetching files from {Directory}", settings.RemoteDirectory);

            // Получаем список файлов
            var remoteFiles = await _remoteFileService.GetFilesAsync(
                settings.RemoteDirectory,
                cts.Token);

            if (remoteFiles.Count == 0)
            {
                var noFilesMsg = Loc.Tr("Status.Main.NoTraceFilesOnServer");
                StatusMessage = noFilesMsg;
                _toasts?.Warning(noFilesMsg);
                Logger.Warn("No files found in {Directory}", settings.RemoteDirectory);
                return;
            }

            // Папка для скачивания зависит от флага удаления локальных файлов:
            //  • удаляем после обработки → временный каталог (целиком удаляется в finally);
            //  • оставляем файлы → стабильная папка приложения, чтобы файлы не пропали.
            // Путь вычисляем ДО окна выбора, чтобы окно могло проверить свободное место,
            // и используем тот же путь для фактического скачивания.
            deleteLocalFilesAfterProcessing = settings.DeleteAfterProcessingOnLocaleMachine;

            downloadDirectory = deleteLocalFilesAfterProcessing
                ? Path.Combine(Path.GetTempPath(), "FirebirdTraceAnalyzer", Guid.NewGuid().ToString())
                : _settingsService.GetRemoteDownloadDirectory();

            // Показываем диалог выбора файлов как встроенный оверлей (передаём целевую папку для проверки места)
            var selectionViewModel = CreateFileSelectionViewModel(settings, remoteFiles, downloadDirectory);

            var selectedFiles = await Dialogs.ShowDialogAsync<IReadOnlyList<RemoteFileInfo>>(selectionViewModel);

            if (selectedFiles == null || selectedFiles.Count == 0)
            {
                StatusMessage = Loc.Tr("Status.Main.NoFilesSelected");
                _sshConnectionService.Disconnect();
                return;
            }

            // Создаём каталог только после подтверждения выбора.
            Directory.CreateDirectory(downloadDirectory);

            // Последовательно: сначала скачиваем все файлы, затем парсим. Пофайловый пересчёт
            // фильтров/сортировки/статистики (прежний overlap-режим) убран — он давал кратный рост
            // времени и памяти на больших наборах, а выигрыш от совмещения был мизерным (доминирует сеть).
            var downloadedPaths = await DownloadFilesWithProgressAsync(
                selectedFiles,
                downloadDirectory,
                settings.DeleteAfterProcessingFromServer,
                cts.Token);

            var (processedCount, skippedTotal) = await ProcessDownloadedFilesAsync(
                downloadedPaths,
                deleteLocalFilesAfterProcessing,
                cts.Token);

            var msg = string.Format(Loc.Tr("Status.Main.SuccessfullyProcessedRemote"), processedCount);
            StatusMessage = msg;
            ShowLoadFeedbackToast(processedCount, skippedTotal, msg);
            Logger.Info("Remote files processed: {Count}", processedCount);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.Tr("Status.Main.RemoteLoadingCancelled");
            Logger.Info("Remote file loading cancelled by user.");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error loading remote files");
            var msg = string.Format(Loc.Tr("Status.Main.RemoteLoadingError"), ex.Message);
            StatusMessage = msg;
            _toasts?.Error(msg);
        }
        finally
        {
            _sshConnectionService.Disconnect();

            if (cts != null)
            {
                _loadingCts = null;
                cts.Dispose();
            }

            // Удаляем каталог скачивания только если пользователь включил удаление локальных
            // файлов после обработки. Иначе файлы остаются в стабильной папке приложения.
            if (deleteLocalFilesAfterProcessing && !string.IsNullOrEmpty(downloadDirectory))
            {
                try
                {
                    if (Directory.Exists(downloadDirectory))
                        Directory.Delete(downloadDirectory, true);
                }
                catch (Exception ex)
                {
                    Logger.Warn(ex, "Failed to delete download directory: {Path}", downloadDirectory);
                }
            }

            IsFileLoading = false;
            LoadProgress = 0;
            OpenRemoteFileCommand.NotifyCanExecuteChanged();
            OpenLocalFileCommand.NotifyCanExecuteChanged();
        }
    }

    private RemoteFileSelectionViewModel CreateFileSelectionViewModel(
        SshConnectionSettings settings,
        IReadOnlyList<RemoteFileInfo> files,
        string downloadDirectory)
    {
        var viewModel = new RemoteFileSelectionViewModel(_toasts);
        viewModel.Initialize(
            settings.Hostname,
            settings.Port,
            settings.RemoteDirectory,
            files);

        viewModel.DeleteAfterProcessing = settings.DeleteAfterProcessingFromServer;

        // Целевая папка скачивания — для проверки свободного места перед подтверждением.
        viewModel.TargetDownloadDirectory = downloadDirectory;

        // Источник обновления списка: команда RefreshAsync во ViewModel сама асинхронна,
        // отменяема и сама маршалит обновление списка (выполняется на UI-потоке).
        viewModel.SetRefreshCallback(token =>
            _remoteFileService.GetFilesAsync(settings.RemoteDirectory, token));

        return viewModel;
    }

    /// <summary>Выносит текущую загрузку из док-панели в отдельное окно.</summary>
    [RelayCommand]
    private void PopOutDownload()
    {
        if (ActiveDownload is null)
            return;

        var window = new DownloadProgressWindow(ActiveDownload);

        // Закрытие окна (X) во время загрузки не отменяет её, а возвращает в док-панель.
        window.Closing += (_, _) =>
        {
            _downloadWindow = null;
            if (ActiveDownload is { IsDownloading: true })
                IsDownloadPoppedOut = false;
        };

        _downloadWindow = window;
        IsDownloadPoppedOut = true;

        var owner = _windowProvider?.GetCurrent() as Window;
        if (owner is not null)
            window.Show(owner);
        else
            window.Show();
    }

    private async Task<IReadOnlyList<string>> DownloadFilesWithProgressAsync(
        IReadOnlyList<RemoteFileInfo> files,
        string downloadDirectory,
        bool deleteAfterDownload,
        CancellationToken cancellationToken)
    {
        var progressViewModel = new DownloadProgressViewModel(_toasts);
        progressViewModel.Initialize(files);

        var downloadedPaths = new List<string>();

        // Презентация: сразу мини-панелью снизу-справа (немодально). Вынос в окно — по кнопке.
        ActiveDownload = progressViewModel;
        IsDownloadPoppedOut = false;

        try
        {
            IProgress<(int FileIndex, int TotalFiles, long BytesTransferred, long TotalBytes)> progress =
                new Progress<(int FileIndex, int TotalFiles, long BytesTransferred, long TotalBytes)>(p =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        progressViewModel.UpdateProgress(p.FileIndex, p.TotalFiles, p.BytesTransferred,
                            p.TotalBytes);
                    });
                });

            // Подписываемся на отмену
            progressViewModel.CancelRequested += (_, _) => { _loadingCts?.Cancel(); };

            for (var i = 0; i < files.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var file = files[i];

                await Dispatcher.UIThread.InvokeAsync(() => { progressViewModel.FileStarted(file.FileName); });

                var fileProgress = new Progress<(long BytesTransferred, long TotalBytes)>(p =>
                {
                    progress.Report((i, files.Count, p.BytesTransferred, p.TotalBytes));
                });

                var downloadSw = Stopwatch.StartNew();
                var localPath = await _remoteFileService.DownloadFileAsync(
                    file,
                    downloadDirectory,
                    fileProgress,
                    cancellationToken);
                downloadSw.Stop();

                downloadedPaths.Add(localPath);

                var downloadedBytes = TryGetFileSize(localPath);
                Telemetry?.RecordDownload(Path.GetFileName(localPath), downloadSw.ElapsedMilliseconds, downloadedBytes);

                await Dispatcher.UIThread.InvokeAsync(() => { progressViewModel.FileCompleted(file.FileName); });
            }

            // Удаляем с сервера если нужно
            if (deleteAfterDownload)
            {
                StatusMessage = Loc.Tr("Status.Main.DeletingFromServer");
                var remotePaths = files.Select(f => f.FullPath).ToList();
                await _remoteFileService.DeleteFilesAsync(remotePaths, cancellationToken);
                Logger.Info("Deleted {Count} files from server", remotePaths.Count);
            }

            await Dispatcher.UIThread.InvokeAsync(() => { progressViewModel.DownloadCompleted(); });

            // Ждём 2 секунды, чтобы пользователь увидел завершение
            await Task.Delay(DownloadCompletionLingerDelay, cancellationToken);

            return downloadedPaths;
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { progressViewModel.DownloadFailed(ex.Message); });

            throw;
        }
        finally
        {
            // Гарантированно убираем презентацию при любом исходе (док и/или вынесенное окно).
            // IsDownloading снимаем заранее, чтобы обработчик Closing не вернул окно в док.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                progressViewModel.IsDownloading = false;
                _downloadWindow?.Close();
                _downloadWindow = null;
                ActiveDownload = null;
                IsDownloadPoppedOut = false;
            });
        }
    }

    /// <summary>
    /// Последовательная обработка: все файлы уже скачаны, парсим их по списку.
    /// Возвращает число реально добавленных (не-дубликатных) файлов.
    /// </summary>
    private async Task<(int Added, int Skipped)> ProcessDownloadedFilesAsync(
        IReadOnlyList<string> downloadedPaths,
        bool deleteAfterProcessing,
        CancellationToken cancellationToken)
    {
        var addedCount = 0;
        var skippedTotal = 0;

        try
        {
            _isBatchUpdate = true;

            foreach (var path in downloadedPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var addedModel = await ProcessSingleDownloadedFileAsync(path, deleteAfterProcessing, cancellationToken);
                if (addedModel is not null)
                {
                    addedCount++;
                    skippedTotal += addedModel.SkippedBlocks ?? 0;
                }
            }
        }
        finally
        {
            _isBatchUpdate = false;
            // Каталог скачивания удаляется в OpenRemoteFileAsync (finally) только если пользователь
            // включил удаление локальных файлов после обработки.
        }

        if (addedCount > 0)
        {
            var finalizeSw = Stopwatch.StartNew();
            ApplyAllFilters();
            finalizeSw.Stop();
            Telemetry?.AddFinalize(finalizeSw.ElapsedMilliseconds);
        }

        StatusMessage = string.Format(Loc.Tr("Status.Main.ProcessedRemoteFiles"), addedCount);

        return (addedCount, skippedTotal);
    }

    /// <summary>
    /// Обрабатывает один скачанный файл: проверка существования, хэш, отсев дубликатов, парсинг,
    /// добавление карточки файла и (опционально) удаление локального файла. Возвращает модель
    /// добавленного файла или <c>null</c>, если файл пропущен (не найден / дубликат).
    /// </summary>
    private async Task<TraceFileInfoModel?> ProcessSingleDownloadedFileAsync(
        string path,
        bool deleteAfterProcessing,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var fileInfo = new FileInfo(path);

        if (!fileInfo.Exists)
        {
            Logger.Warn("Downloaded file not found: {Path}", path);
            return null;
        }

        StatusMessage = string.Format(Loc.Tr("Status.Main.ProcessingFile"), fileInfo.Name);

        var fileHash = await _ingestion!.ComputeHashAsync(path, cancellationToken);

        if (IsDuplicate(fileHash))
        {
            Logger.Warn("Duplicate file skipped: {FilePath}", path);

            // Удаляем дубликат с диска только если включено удаление локальных файлов
            if (deleteAfterProcessing)
            {
                try
                {
                    File.Delete(path);
                }
                catch (Exception ex)
                {
                    // Пользователь просил удалить файл после обработки: если это не
                    // удалось, он останется на диске — молча оставлять нельзя.
                    Logger.Warn(ex, "Failed to delete source file after processing: {Path}", path);
                }
            }

            return null;
        }

        var traceModel = await ParseFileAsync(fileInfo, fileHash, cancellationToken, ParseSource.RemoteParse);

        var cardName = traceModel.FileName;
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var sw = Stopwatch.StartNew();
            FileCards.Add(CreateFileCardViewModel(traceModel));
            sw.Stop();
            Telemetry?.AddUi(cardName, sw.ElapsedMilliseconds);
        });

        // Удаляем локальный файл после обработки только если пользователь это выбрал
        if (deleteAfterProcessing)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Failed to delete local file: {Path}", path);
            }
        }

        return traceModel;
    }

    #endregion

    #region SSH Dependencies

    private readonly ISshConnectionService _sshConnectionService;
    private readonly IRemoteFileService _remoteFileService;

    #endregion

    #region Reparse Operations

    [RelayCommand(CanExecute = nameof(CanReparseFiles))]
    private async Task ReparseAllFilesAsync(CancellationToken cancellationToken)
    {
        if (FileCards.Count == 0)
        {
            var msg = Loc.Tr("Status.Main.NoFilesToReprocess");
            StatusMessage = msg;
            _toasts?.Warning(msg);
            return;
        }

        IsFileLoading = true;
        NotifyCommandsCanExecuteChanged();

        try
        {
            _isBatchUpdate = true;
            using var bg = _backgroundTasks?.Begin("reparse", Loc.Tr("Background.Reparsing"));

            var allCards = FileCards.ToList();
            StatusMessage = string.Format(Loc.Tr("Status.Main.ReprocessingAllStart"), allCards.Count);

            var skippedInBatch = 0;
            for (var i = 0; i < allCards.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var card = allCards[i];
                StatusMessage = string.Format(Loc.Tr("Status.Main.ReprocessingProgress"), i + 1, allCards.Count, card.FileInfo.FileName);

                skippedInBatch += await ReparseTraceFileAsync(card, cancellationToken) ?? 0;
            }

            var msg = string.Format(Loc.Tr("Status.Main.AllFilesReprocessed"), allCards.Count);
            StatusMessage = msg;
            ShowLoadFeedbackToast(allCards.Count, skippedInBatch, msg);
            Logger.Info("Reprocessing completed: {Count} files", allCards.Count);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.Tr("Status.Main.ReprocessingCancelled");
            Logger.Info("Reprocessing cancelled.");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error during reprocessing");
            var msg = string.Format(Loc.Tr("Status.Main.ReprocessingError"), ex.Message);
            StatusMessage = msg;
            _toasts?.Error(msg);
        }
        finally
        {
            _isBatchUpdate = false;
            IsFileLoading = false;

            ApplyAllFilters();

            NotifyCommandsCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanReparseSelectedFiles))]
    private async Task ReparseSelectedFilesAsync(CancellationToken cancellationToken)
    {
        if (SelectedFileCards.Count == 0)
        {
            var msg = Loc.Tr("Status.Main.NoFilesSelectedForReprocessing");
            StatusMessage = msg;
            _toasts?.Warning(msg);
            return;
        }

        IsFileLoading = true;
        NotifyCommandsCanExecuteChanged();

        try
        {
            _isBatchUpdate = true;
            using var bg = _backgroundTasks?.Begin("reparse", Loc.Tr("Background.Reparsing"));

            var selectedCards = SelectedFileCards.ToList();
            StatusMessage = string.Format(Loc.Tr("Status.Main.ReprocessingSelectedStart"), selectedCards.Count);

            var skippedInBatch = 0;
            for (var i = 0; i < selectedCards.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var card = selectedCards[i];
                StatusMessage = string.Format(Loc.Tr("Status.Main.ReprocessingProgress"), i + 1, selectedCards.Count, card.FileInfo.FileName);

                skippedInBatch += await ReparseTraceFileAsync(card, cancellationToken) ?? 0;
            }

            var msg = string.Format(Loc.Tr("Status.Main.SelectedFilesReprocessed"), selectedCards.Count);
            StatusMessage = msg;
            ShowLoadFeedbackToast(selectedCards.Count, skippedInBatch, msg);
            Logger.Info("Selected files reprocessed: {Count}", selectedCards.Count);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = Loc.Tr("Status.Main.ReprocessingCancelled");
            Logger.Info("Selected files reprocessing cancelled.");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error reprocessing selected files");
            var msg = string.Format(Loc.Tr("Status.Main.ReprocessingError"), ex.Message);
            StatusMessage = msg;
            _toasts?.Error(msg);
        }
        finally
        {
            _isBatchUpdate = false;
            IsFileLoading = false;

            ApplyAllFilters();

            NotifyCommandsCanExecuteChanged();
        }
    }

    private async Task<int?> ReparseTraceFileAsync(FileCardViewModel card,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var fileInfo = new FileInfo(card.FileInfo.FilePath);

            if (!fileInfo.Exists)
            {
                var msg = string.Format(Loc.Tr("Status.Main.FileNotFound"), card.FileInfo.FileName);
                StatusMessage = msg;
                _toasts?.Warning(msg);
                Logger.Warn("File not found for reparse: {Path}", card.FileInfo.FilePath);
                return null;
            }

            // reparse: не удаляем из стора — ParseFileAsync тут же перезапишет файл (иначе гонка «удаление после записи»).
            RemoveFileEvents(card.FileInfo.FileHash, removeFromStore: false);

            var updatedModel = await ParseFileAsync(fileInfo, card.FileInfo.FileHash, cancellationToken);

            await Dispatcher.UIThread.InvokeAsync(() => card.FileInfo = updatedModel);

            Logger.Info("File reparsed: {FileName}", card.FileInfo.FileName);
            // Возвращаем счётчик пропусков свежего разбора: вызывающий поток агрегирует его для тоста.
            return updatedModel.SkippedBlocks;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error reparsing file: {FileName}", card.FileInfo.FileName);
            var msg = string.Format(Loc.Tr("Status.Main.ReparseError"), card.FileInfo.FileName, ex.Message);
            StatusMessage = msg;
            _toasts?.Error(msg);
            return null;
        }
    }

    private bool CanReparseFiles()
    {
        return !IsFileLoading && FileCards.Count > 0;
    }

    private bool CanReparseSelectedFiles()
    {
        return !IsFileLoading && SelectedFileCards.Count > 0;
    }

    #endregion

    #region Close File Operations

    /// <summary>Закрывает все файлы</summary>
    [RelayCommand(CanExecute = nameof(CanCloseAllFiles))]
    private void CloseAllFiles()
    {
        if (FileCards.Count == 0)
        {
            var msg = Loc.Tr("Status.Main.NoFilesToClose");
            StatusMessage = msg;
            _toasts?.Warning(msg);
            return;
        }

        try
        {
            _isBatchUpdate = true;

            var count = FileCards.Count;

            // ✅ Очищаем списки в _eventsByFileHash перед очисткой словаря
            foreach (var eventList in _eventsByFileHash.Values) eventList.Clear();

            // Очищаем все коллекции
            FileCards.Clear();
            AllEvents.Clear();
            _durationsDirty = true;
            VisibleEvents.Clear();
            _eventsByFileHash.Clear();

            // Зеркало сессии: пустая сессия → пустое хранилище.
            _storeCoordinator?.ClearIfSession();

            var msg = string.Format(Loc.Tr("Status.Main.ClosedAllFiles"), count);
            StatusMessage = msg;
            _toasts?.Success(msg);
            Logger.Info("All files closed: {Count}", count);
            // Ручной блокирующий GC.Collect убран: он давал заметный фриз UI при закрытии файлов
            // без реальной пользы — рантайм соберёт память сам.
        }
        finally
        {
            _isBatchUpdate = false;
        }

        // Обновляем UI после очистки
        UpdateAvailableFilters();
        UpdateAvailableSorts();
        UpdateStatistics();
    }

    /// <summary>Закрытие выбранных файлов</summary>
    [RelayCommand(CanExecute = nameof(CanCloseSelectedFiles))]
    private void CloseSelectedFiles()
    {
        if (SelectedFileCards.Count == 0)
        {
            var msg = Loc.Tr("Status.Main.NoFilesSelectedToClose");
            StatusMessage = msg;
            _toasts?.Warning(msg);
            return;
        }

        try
        {
            _isBatchUpdate = true;

            var selectedCards = SelectedFileCards.ToList();

            // Удаляем события всех файлов ОДНОЙ операцией
            var hashesToRemove = selectedCards.Select(c => c.FileInfo.FileHash).ToList();
            RemoveMultipleFileEvents(hashesToRemove);

            // Удаляем карточки
            foreach (var card in selectedCards) FileCards.Remove(card);

            var msg = string.Format(Loc.Tr("Status.Main.ClosedSelectedFiles"), selectedCards.Count);
            StatusMessage = msg;
            _toasts?.Success(msg);
            Logger.Info("Selected files closed: {Count}", selectedCards.Count);
        }
        finally
        {
            _isBatchUpdate = false;
        }

        // Обновляем UI после удаления
        ApplyAllFilters();
    }

    private bool CanCloseAllFiles()
    {
        return !IsFileLoading && FileCards.Count > 0;
    }

    private bool CanCloseSelectedFiles()
    {
        return !IsFileLoading && SelectedFileCards.Count > 0;
    }

    #endregion

    #region UI Commands

    [RelayCommand]
    private void SwitchVisibleTraceFilesSection()
    {
        IsTraceFilesSectionVisible = !IsTraceFilesSectionVisible;
    }

    [RelayCommand]
    private void SwitchVisibleSearchSection()
    {
        IsSearchSectionVisible = !IsSearchSectionVisible;
    }

    [RelayCommand]
    private void SwitchEventsSectionVisible()
    {
        IsEventsSectionVisible = !IsEventsSectionVisible;
    }

    [RelayCommand]
    private void SwitchStatisticsSectionVisible()
    {
        IsStatisticsSectionVisible = !IsStatisticsSectionVisible;
    }

    [RelayCommand]
    private void SwitchLogsSectionVisible()
    {
        IsLogsSectionVisible = !IsLogsSectionVisible;
    }

    /// <summary>Открывает встроенное окно управления плагинами.</summary>
    [RelayCommand]
    private async Task OpenPluginsAsync()
    {
        if (Dialogs.CurrentDialog != null) return; // не открывать поверх уже открытого модала
        await ShowPluginsDialogAsync(showCollisions: false);
    }

    /// <summary>Открывает окно управления хранилищем событий (статистика + удаление/очистка).</summary>
    [RelayCommand]
    private async Task OpenStoreManagementAsync()
    {
        if (Dialogs.CurrentDialog != null) return; // не открывать поверх уже открытого модала
        try
        {
            var dispatcher = _storeDispatcher?.Value;
            var windowProvider = _windowProvider;
            if (dispatcher is null || windowProvider is null)
            {
                var msg = Loc.Tr("Store.Manage.Unavailable");
                StatusMessage = msg;
                _toasts?.Warning(msg);
                return;
            }

            var vm = new StoreManagementViewModel(dispatcher, windowProvider, Dialogs, _settingsService, BackgroundTasks, _toasts);

            // Грузим статистику/список в фоне: окно открывается сразу (с индикатором занятости),
            // а не ждёт, пока чтение проберётся сквозь очередь фоновых записей в стор.
            _ = vm.LoadAsync();

            // Диалог возвращает выбранные файлы, если пользователь нажал «Загрузить в сессию»
            // (для накопительного архива — подгрузка среза без повторного парсинга).
            var toLoad = await Dialogs.ShowDialogAsync<IReadOnlyList<TraceFileInfoModel>>(vm);
            if (toLoad is { Count: > 0 })
                await RestoreFilesAsync(toLoad);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error opening store management window");
            StatusMessage = string.Format(Loc.Tr("Status.Main.Error"), ex.Message);
        }
    }

    /// <summary>Открывает окно «Анализ хранилища» — произвольный SQL/агрегаты по накопительному архиву.</summary>
    [RelayCommand]
    private async Task OpenStorageAnalysisAsync()
    {
        if (Dialogs.CurrentDialog != null) return; // не открывать поверх уже открытого модала
        try
        {
            var dispatcher = _storeDispatcher?.Value;
            var windowProvider = _windowProvider;
            if (dispatcher is null || windowProvider is null)
            {
                var msg = Loc.Tr("Store.Manage.Unavailable");
                StatusMessage = msg;
                _toasts?.Warning(msg);
                return;
            }

            var vm = new StorageAnalyticsViewModel(dispatcher, windowProvider, _toasts);
            _ = vm.LoadAsync();

            await Dialogs.ShowDialogAsync<object>(vm);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error opening storage analysis window");
            StatusMessage = string.Format(Loc.Tr("Status.Main.Error"), ex.Message);
        }
    }

    /// <summary>Открывает окно «Статистика парсера» (только при включённом режиме разработчика).</summary>
    [RelayCommand]
    private async Task OpenParserStatisticsAsync()
    {
        if (Dialogs.CurrentDialog != null) return; // не открывать поверх уже открытого модала
        try
        {
            var telemetry = _telemetry;
            if (telemetry is null)
                return;

            var vm = new ParserStatisticsViewModel(telemetry);
            vm.Load();
            await Dialogs.ShowDialogAsync<object>(vm);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error opening parser statistics window");
            StatusMessage = string.Format(Loc.Tr("Status.Main.Error"), ex.Message);
        }
    }

    private async Task ShowPluginsDialogAsync(bool showCollisions)
    {
        try
        {
            var vm = new PluginsViewModel(_pluginManager, _fileDialogService, Dialogs);
            vm.LoadPlugins();
            if (showCollisions && vm.HasCollisions)
                vm.ShowCollisions = true;
            await Dialogs.ShowDialogAsync<object>(vm);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error opening plugins window");
            StatusMessage = string.Format(Loc.Tr("Status.Main.Error"), ex.Message);
        }
    }

    /// <summary>
    /// На старте: если прошлый запуск завершился фатально, показывает уведомление с crash-отчётом
    /// (версия, время, тип исключения) и кнопками «открыть лог / папку логов». Вызывается до окна
    /// восстановления сессии: падение объясняет, зачем восстановление. Отчёт гасится после
    /// закрытия — уведомление показывается один раз.
    /// </summary>
    public async Task PromptCrashNoticeAsync()
    {
        if (_crashReportStore is null)
            return;

        CrashReportInfo? report;
        try
        {
            report = _crashReportStore.TryGetLatest();
        }
        catch (Exception ex)
        {
            Logger.Warn(ex, "Failed to read crash report");
            return;
        }

        if (report is null)
            return;

        // Лог упавшего запуска мог ротироваться: если файла нет, открываем текущий app-лог.
        var logFilePath = File.Exists(report.LogPath) ? report.LogPath : LogConfiguration.CurrentAppLogFile;

        var noticeViewModel = new CrashNoticeViewModel();
        noticeViewModel.Initialize(report, logFilePath, _fileDialogService);

        try
        {
            await Dialogs.ShowDialogAsync<object?>(noticeViewModel);
        }
        finally
        {
            // Любое закрытие трактуем как «прочитано» и гасим ВСЕ отчёты, а не только
            // показанный: иначе старейший покажется при следующем запуске повторно.
            // Полная история падений и так живёт в логе приложения (Fatal-записи).
            try
            {
                _crashReportStore.DeleteAll();
            }
            catch (Exception ex)
            {
                Logger.Warn(ex, "Failed to delete crash reports");
            }
        }
    }

    /// <summary>
    /// На старте (только режим Session — «зеркало сессии»): если в хранилище остались файлы прошлой
    /// сессии (например, после падения/зависания), предлагает выбрать и восстановить их из хранилища
    /// без повторного парсинга. В Accumulate архив может быть огромным — там восстановление не к месту
    /// (доступ к архиву — через отдельное окно управления/анализа).
    /// </summary>
    public async Task PromptSessionRecoveryAsync()
    {
        // Только зеркало сессии: восстанавливаем рабочий набор, а не весь накопительный архив.
        if (_appSettings.StorageMode != StorageMode.Session || _storeCoordinator is not { IsEnabled: true })
            return;

        // Уже есть открытые файлы — не мешаем начатой работе.
        if (FileCards.Count > 0)
            return;

        var manifest = await _storeCoordinator.ListFilesAsync();
        if (manifest.Count == 0)
            return;

        var recoveryViewModel = new SessionRecoveryViewModel();
        recoveryViewModel.Initialize(manifest.ToList());

        var selected = await Dialogs.ShowDialogAsync<IReadOnlyList<TraceFileInfoModel>>(recoveryViewModel);
        if (selected is null || selected.Count == 0)
            return;

        await RestoreFilesAsync(selected);
    }

    /// <summary>
    /// Загружает выбранные при восстановлении файлы из хранилища в рабочий набор. Чтение с диска
    /// (без парсинга и без повторной записи в стор), карточки добавляются на UI-потоке.
    /// </summary>
    private async Task RestoreFilesAsync(IReadOnlyList<TraceFileInfoModel> files)
    {
        var restored = 0;

        try
        {
            _isBatchUpdate = true;

            foreach (var model in files)
            {
                if (IsDuplicate(model.FileHash))
                    continue;

                IReadOnlyList<EventBase> events;
                try
                {
                    events = _storeCoordinator is null
                        ? []
                        : await _storeCoordinator.ReadFileAsync(model.FileHash);
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "EventStore: failed to restore file {Hash}", model.FileHash);
                    continue;
                }

                var list = events as List<EventBase> ?? events.ToList();
                _eventsByFileHash[model.FileHash] = list;
                AllEvents.AddRange(list);
                _durationsDirty = true;

                var card = model;
                await Dispatcher.UIThread.InvokeAsync(() => FileCards.Add(CreateFileCardViewModel(card)));
                restored++;
            }
        }
        finally
        {
            _isBatchUpdate = false;
        }

        if (restored > 0)
            ApplyAllFilters();

        var msg = string.Format(Loc.Tr("Status.Main.SessionRestored"), restored);
        StatusMessage = msg;
        if (restored > 0)
            _toasts?.Success(msg); // не показываем тост «восстановлено 0» при старте
        Logger.Info("Session recovery: restored {Count} file(s) from store", restored);
    }

    /// <summary>
    /// На старте: если есть неразрешённые коллизии плагинов (включено более одного с одним Id),
    /// открывает окно плагинов сразу на разделе коллизий, чтобы пользователь выбрал. Необязательно —
    /// окно можно просто закрыть.
    /// </summary>
    public async Task PromptUnresolvedCollisionsAsync()
    {
        if (_pluginManager.HasUnresolvedCollisions())
            await ShowPluginsDialogAsync(showCollisions: true);
    }

    /// <summary>Открывает окно настроек приложения.</summary>
    [RelayCommand]
    private async Task OpenSettingsAsync()
    {
        if (Dialogs.CurrentDialog != null) return; // не открывать поверх уже открытого модала
        try
        {
            if (_navigation is null)
            {
                StatusMessage = Loc.Tr("Status.Main.SettingsServiceNotAvailable");
                return;
            }

            var changed = await _navigation.ShowDialogAsync<SettingsWindowViewModel, bool>();

            if (!changed)
                return;

            // Подтягиваем сохранённые значения в живые свойства окна. _appSettings/_uiSettings —
            // те же экземпляры, что и в SettingsService, поэтому уже содержат новые значения.
            ApplyUiSectionVisibilityFromSettings();
            IsClassicSearch = _appSettings.IsClassicSearch;
            IsStatisticsMode = _appSettings.StatisticsMode;
            IsInspectorMode = _appSettings.InspectorMode;

            var msg = Loc.Tr("Status.Main.SettingsUpdated");
            StatusMessage = msg;
            _toasts?.Success(msg);
            Logger.Info("Settings updated from settings window");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error opening settings window");
            StatusMessage = string.Format(Loc.Tr("Status.Main.Error"), ex.Message);
        }
    }

    /// <summary>Открывает диалог «О программе» (без результата; закрытие — Esc/клик по фону).</summary>
    [RelayCommand]
    private async Task OpenAboutAsync()
    {
        if (Dialogs.CurrentDialog != null) return; // не открывать поверх уже открытого модала
        try
        {
            if (_navigation is null)
                return;

            await _navigation.ShowDialogAsync<AboutDialogViewModel, object?>(
                vm => vm.StartBackgroundChecks());
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Error opening about dialog");
        }
    }

    /// <summary>
    /// Автопроверка обновлений на старте: не чаще раза в сутки (штамп LastUpdateCheckUtc в
    /// settings.json, пишется ДО запроса — чтобы оффлайн-запуск не долбил API при каждом старте).
    /// Тихая деградация при любой неудаче; нашлась новая версия — один тост с действием «О программе».
    /// </summary>
    public async Task CheckForUpdateOnStartupAsync()
    {
        if (_updateCheckService is null || !_appSettings.UpdateCheckEnabled)
            return;

        // Троттлинг вынесен в чистую функцию Core/UpdateCheckThrottle (тестируемость);
        // штамп из будущего трактуется как «пора» — иначе перевод часов блокирует проверки.
        if (!UpdateCheckThrottle.IsDue(_appSettings.LastUpdateCheckUtc, DateTime.UtcNow))
            return;

        _appSettings.LastUpdateCheckUtc = DateTime.UtcNow;
        _settingsService.Save();

        var result = await _updateCheckService.CheckLatestAsync();
        if (!result.Success || !SemVerLite.IsNewer(result.LatestVersion, AppVersion.Current))
            return;

        Logger.Info("Update available: {Latest} (current {Current})",
            result.LatestVersion, AppVersion.Current);
        _toasts?.Warning(
            string.Format(Loc.Tr("Toast.UpdateAvailable"), result.LatestVersion),
            null,
            Loc.Tr("Toast.UpdateAvailable.OpenAbout"),
            () => OpenAboutCommand.Execute(null));
    }

    [RelayCommand]
    private void GoToFactorySettingsSection()
    {
        // Сброс должен вернуть ЗАВОДСКИЕ значения (из appsettings.json), а не перечитать
        // сохранённые настройки — те совпадают с текущим состоянием, поэтому раньше сброс был no-op.
        var defaults = _settingsService?.GetDefaults().Ui;
        IsTraceFilesSectionVisible = defaults?.Files ?? true;
        IsSearchSectionVisible = defaults?.Search ?? true;
        IsEventsSectionVisible = defaults?.Events ?? true;
        IsStatisticsSectionVisible = defaults?.Statistics ?? true;
        IsLogsSectionVisible = defaults?.Logs ?? false;

        // Гарантированно зафиксировать сброшенное состояние (если ни одно свойство не изменилось,
        // OnChanged не сработает — сохраняем явно).
        PersistUiSettings();

        Logger.Info("Factory settings restored.");
        var msg = Loc.Tr("Status.Main.FactorySettingsRestored");
        StatusMessage = msg;
        _toasts?.Success(msg);
    }

    #endregion

    #region Utilities

    partial void OnIsFileLoadingChanged(bool value)
    {
        NotifyCommandsCanExecuteChanged();
    }

    partial void OnIsReportGeneratingChanged(bool value)
    {
        // Генерация отчёта делит гвард CanOpenFile — переоценить те же команды, что и при загрузке.
        NotifyCommandsCanExecuteChanged();
    }

    private void NotifyCommandsCanExecuteChanged()
    {
        OpenLocalFileCommand.NotifyCanExecuteChanged();
        // Обе команды открытия делят CanOpenFile=!IsFileLoading — Remote тоже надо переоценивать,
        // иначе во время локальной загрузки её пункт остаётся активным и стартует вторая параллельная загрузка.
        OpenRemoteFileCommand.NotifyCanExecuteChanged();
        CancelLoadingCommand.NotifyCanExecuteChanged();
        ReparseAllFilesCommand.NotifyCanExecuteChanged();
        ReparseSelectedFilesCommand.NotifyCanExecuteChanged();
        CloseAllFilesCommand.NotifyCanExecuteChanged();
        CloseSelectedFilesCommand.NotifyCanExecuteChanged();
        // Быстрый отчёт тоже на CanOpenFile: блокируется во время загрузки и другой генерации.
        GenerateQuickReportCommand.NotifyCanExecuteChanged();
    }

    private void UpdateStatistics()
    {
        var totalEvents = FileCards.Sum(f => f.FileInfo.EventCount);

        StatisticInfoModels.UpdateStatistics([
            new StatisticInfoModel(Loc.Tr("Status.Main.StatFiles"), FileCards.Count.ToString()),
            new StatisticInfoModel(Loc.Tr("Status.Main.StatAllEvents"), totalEvents.ToString("N0")),
            new StatisticInfoModel(Loc.Tr("Status.Main.StatVisibleEvents"), VisibleEvents.Count.ToString("N0"))
        ]);
    }

    /// <summary>Размер файла в байтах или 0, если недоступен (для телеметрии — не критично).</summary>
    private static long TryGetFileSize(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
    }

    private static string BuildFileAddingStatusMessage(int addedCount, int duplicateCount)
    {
        return (addedCount, duplicateCount) switch
        {
            (> 0, > 0) => string.Format(Loc.Tr("Status.Main.LoadedWithDuplicates"), addedCount, duplicateCount),
            (> 0, 0) => string.Format(Loc.Tr("Status.Main.Loaded"), addedCount),
            (0, > 0) => Loc.Tr("Status.Main.NoFilesLoadedAllDuplicates"),
            _ => Loc.Tr("Status.Main.NoFilesSelected")
        };
    }

    #endregion
}