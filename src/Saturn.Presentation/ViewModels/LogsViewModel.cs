using System.Text;
using Saturn.Core.Models;
using Saturn.Core.Platform;
using Saturn.Core.Utils;
using Saturn.Presentation.Services;

namespace Saturn.Presentation.ViewModels;

public sealed class LogsViewModel : ObservableObject, IDisposable
{
    private const int MaxEntries = 4000;
    private readonly IAppPaths _paths;
    private readonly IUiDispatcher _dispatcher;
    private readonly IDialogService _dialogs;
    private readonly IClipboardService _clipboard;
    private readonly IShellLauncher _shell;
    private readonly List<LogEntry> _all = [];
    private readonly Action<LogEntry> _entryHandler;
    private string _search = "";
    private int _levelIndex;
    private int _sourceIndex;
    private bool _autoScroll = true;
    private LogEntry? _selected;

    public LogsViewModel(PresentationServices services)
    {
        _paths = services.Paths;
        _dispatcher = services.Dispatcher;
        _dialogs = services.Dialogs;
        _clipboard = services.Clipboard;
        _shell = services.Shell;
        Entries = [];
        foreach (var entry in AppLog.Snapshot())
        {
            _all.Add(entry);
            if (Matches(entry)) Entries.Add(entry);
        }
        Trim();
        _entryHandler = entry => _dispatcher.Post(() =>
        {
            _all.Add(entry);
            if (_all.Count > MaxEntries) _all.RemoveRange(0, _all.Count - MaxEntries);
            if (Matches(entry))
            {
                Entries.Add(entry);
                while (Entries.Count > MaxEntries) Entries.RemoveAt(0);
            }
            Raise(nameof(CountText), nameof(IsEmpty));
        });
        AppLog.EntryAdded += _entryHandler;
        ClearCommand = new RelayCommand(Clear);
        CopyVisibleCommand = new AsyncRelayCommand(CopyVisibleAsync);
        ExportCommand = new RelayCommand(Export);
        OpenFolderCommand = new RelayCommand(OpenFolder);
        RefreshCommand = new RelayCommand(Rebuild);
    }

    public ObservableCollection<LogEntry> Entries { get; }
    public RelayCommand ClearCommand { get; }
    public AsyncRelayCommand CopyVisibleCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand RefreshCommand { get; }

    public bool IsEmpty => Entries.Count == 0;
    public string CountText => Entries.Count == 1 ? "1 entry" : $"{Entries.Count} entries";

    public string Search
    {
        get => _search;
        set
        {
            if (Set(ref _search, value)) Rebuild();
        }
    }

    public int LevelIndex
    {
        get => _levelIndex;
        set
        {
            if (Set(ref _levelIndex, value)) Rebuild();
        }
    }

    public int SourceIndex
    {
        get => _sourceIndex;
        set
        {
            if (Set(ref _sourceIndex, value)) Rebuild();
        }
    }

    public bool AutoScroll
    {
        get => _autoScroll;
        set => Set(ref _autoScroll, value);
    }

    public LogEntry? SelectedEntry
    {
        get => _selected;
        set => Set(ref _selected, value);
    }

    private bool Matches(LogEntry entry)
    {
        var minimumLevel = _levelIndex switch
        {
            1 => LogLevel.Debug,
            2 => LogLevel.Info,
            3 => LogLevel.Warn,
            4 => LogLevel.Error,
            _ => LogLevel.Trace,
        };
        if (entry.Level < minimumLevel) return false;
        var source = _sourceIndex switch
        {
            1 => "app",
            2 => "engine",
            3 => "router",
            4 => "subscription",
            _ => null,
        };
        if (source != null && entry.Source != source) return false;
        if (!string.IsNullOrWhiteSpace(_search))
        {
            var query = _search.Trim();
            if (!entry.Message.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !entry.Source.Contains(query, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private void Rebuild()
    {
        Entries.Clear();
        foreach (var entry in _all.Where(Matches)) Entries.Add(entry);
        Raise(nameof(IsEmpty), nameof(CountText));
    }

    private void Trim()
    {
        if (_all.Count > MaxEntries) _all.RemoveRange(0, _all.Count - MaxEntries);
    }

    private void Clear()
    {
        _all.Clear();
        Entries.Clear();
        AppLog.Clear();
        Raise(nameof(IsEmpty), nameof(CountText));
    }

    private async Task CopyVisibleAsync()
    {
        var text = new StringBuilder();
        foreach (var entry in Entries) text.AppendLine(entry.ToString());
        try { await _clipboard.SetTextAsync(text.ToString()); } catch { /* ignore */ }
    }

    private void Export()
    {
        try
        {
            var fileName = _dialogs.SaveFile("Export log", [FilePickerFilters.LogText],
                $"st-log-{DateTime.Now:yyyyMMdd-HHmm}.txt");
            if (fileName == null) return;
            var text = new StringBuilder();
            foreach (var entry in Entries) text.AppendLine(entry.ToString());
            AtomicFile.WriteAllText(fileName, text.ToString());
        }
        catch (Exception ex)
        {
            AppLog.Warn("ui", "Export log: " + ex.Message);
        }
    }

    private void OpenFolder() => _shell.OpenFolder(_paths.Logs);

    public void Dispose() => AppLog.EntryAdded -= _entryHandler;
}
