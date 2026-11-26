using NextWin.Infrastructure;

namespace NextWin.Models;

public enum TaskCategory { Safety, Update, Repair, Disk, Diagnostics, Advanced }

public enum OutputEncodingKind { Oem, Utf8, Unicode }

public enum RunStatus { Pending, Running, Succeeded, Failed, Skipped, Cancelled }

/// <summary>Result of an in-process step (<see cref="MaintenanceTask.Action"/>).</summary>
public enum StepOutcome
{
    Succeeded,
    Failed,
    Skipped,
    /// <summary>Stop the whole run (the user declined to continue).</summary>
    StopRun
}

/// <param name="Arguments">May contain the {reportdir} placeholder, resolved at run time.</param>
/// <param name="Condition">If it returns false the step is skipped.</param>
/// <param name="OkExitCodes">Extra exit codes (besides 0) counted as success.</param>
public sealed record CommandStep(
    string FileName,
    string Arguments,
    OutputEncodingKind OutputEncoding = OutputEncodingKind.Oem,
    Func<bool>? Condition = null,
    int[]? OkExitCodes = null);

public sealed class MaintenanceTask : ObservableObject
{
    private bool _isChecked;
    private bool _isAvailable = true;
    private bool _isLocked;
    private RunStatus _status = RunStatus.Pending;
    private int? _exitCode;

    public MaintenanceTask(string id, TaskCategory category, bool defaultEnabled, bool requiresReboot = false)
    {
        Id = id;
        Category = category;
        DefaultEnabled = defaultEnabled;
        RequiresReboot = requiresReboot;
        Loc.Instance.CultureChanged += () =>
        {
            Raise(nameof(Title));
            Raise(nameof(Description));
            Raise(nameof(StatusText));
            Raise(nameof(UnavailableReason));
            Raise(nameof(LinkLabel));
            Raise(nameof(CategoryName));
            Raise(nameof(ProgressText));
        };
    }

    public string Id { get; }
    public TaskCategory Category { get; }
    public bool DefaultEnabled { get; }
    public bool RequiresReboot { get; }
    public string Icon => Id switch
    {
        "restorepoint" => "", "winget" => "", "dism" => "", "sfc" => "",
        "chkdskscan" => "", "chkdskfix" => "", "report" => "", "wsl" => "",
        "memoryusage" => "", "winsat" => "", "cleantemp" => "", "cleanupdates" => "", "cleanwinsxs" => "", "recyclebin" => "",
        _ => ""
    };
    /// <summary>Rough typical duration, used only for the "about N min" estimate.</summary>
    public double EstimatedMinutes => Id switch
    {
        "restorepoint" => 1, "winget" => 6, "dism" => 15, "sfc" => 12, "chkdskscan" => 3,
        "chkdskfix" => 0.5, "report" => 1, "wsl" => 0.2, "memoryusage" => 0.1, "winsat" => 3,
        "cleantemp" => 1, "cleanupdates" => 1, "cleanwinsxs" => 10, "recyclebin" => 0.2, _ => 1
    };
    public string CategoryName => Loc.Instance["Cat_" + Category];
    public string TitleKey => $"Task_{Id}_Title";
    public string DescriptionKey => $"Task_{Id}_Desc";
    public List<CommandStep> Steps { get; } = new();

    /// <summary>Optional availability check; when false the task is shown disabled with UnavailableKey as reason.</summary>
    public Func<bool>? Availability { get; init; }
    public string? UnavailableKey { get; init; }
    public string? LinkUri { get; init; }
    public string? LinkLabelKey { get; init; }

    public bool AskContinueOnFailure { get; init; }
    public bool IsReport { get; init; }
    /// <summary>Changes the system (repairs, updates, deletes): a restore point is made before it.</summary>
    public bool ChangesSystem { get; init; }
    /// <summary>Needs administrator rights: shown with a badge (and unavailable when nextwin is not elevated).</summary>
    public bool RequiresAdmin { get; init; }

    private string _note = "";
    /// <summary>Extra line under the description (e.g. how much disk cleanup can free); empty when there is none.</summary>
    public string Note
    {
        get => _note;
        set { if (Set(ref _note, value ?? "")) { Raise(nameof(HasNote)); Raise(nameof(ShowPlainNote)); Raise(nameof(ShowPreviewNote)); } }
    }
    public bool HasNote => _note.Length > 0;

    private bool _canPreview, _previewOpen, _previewBusy;
    private IReadOnlyList<CleanupPreviewSection> _preview = Array.Empty<CleanupPreviewSection>();

    /// <summary>The note can be clicked to list what this step would delete (disk cleanup cards).</summary>
    public bool CanPreview
    {
        get => _canPreview;
        set { if (Set(ref _canPreview, value)) { Raise(nameof(ShowPlainNote)); Raise(nameof(ShowPreviewNote)); } }
    }
    public bool ShowPlainNote => HasNote && !_canPreview;
    public bool ShowPreviewNote => HasNote && _canPreview;
    public bool PreviewOpen { get => _previewOpen; set => Set(ref _previewOpen, value); }
    public bool PreviewBusy { get => _previewBusy; set => Set(ref _previewBusy, value); }
    public IReadOnlyList<CleanupPreviewSection> Preview
    {
        get => _preview;
        set => Set(ref _preview, value ?? Array.Empty<CleanupPreviewSection>());
    }

    /// <summary>
    /// Runs in-process instead of <see cref="Steps"/> (restore point, disk cleanup). Writes its own log lines to the sink.
    /// Set by the view model, which owns the services it needs.
    /// </summary>
    public Func<NextWin.Services.OutputSink, CancellationToken, Task<StepOutcome>>? Action { get; set; }

    public string Title => Loc.Instance[TitleKey];
    public string Description => Loc.Instance[DescriptionKey];
    public string UnavailableReason => !_isAvailable && UnavailableKey != null ? Loc.Instance[UnavailableKey] : "";
    public string LinkLabel => LinkLabelKey != null ? Loc.Instance[LinkLabelKey] : "";
    public bool ShowUnavailable => !_isAvailable;
    public bool HasLink => !_isAvailable && LinkUri != null;

    public string StatusText
    {
        get
        {
            var t = Loc.Instance["Status_" + _status];
            return _status == RunStatus.Failed && _exitCode is int c ? $"{t} ({c})" : t;
        }
    }

    public bool IsAvailable => _isAvailable;
    public bool CanToggle => _isAvailable && !_isLocked;

    public bool IsLocked
    {
        get => _isLocked;
        set { if (Set(ref _isLocked, value)) Raise(nameof(CanToggle)); }
    }

    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }

    public RunStatus Status
    {
        get => _status;
        set { if (Set(ref _status, value)) { Raise(nameof(StatusText)); Raise(nameof(TopLit)); } }
    }

    public int? ExitCode
    {
        get => _exitCode;
        set { if (Set(ref _exitCode, value)) Raise(nameof(StatusText)); }
    }

    // ---- Pipeline presentation (set by the view model) ----
    private bool _isFirstStep, _isLastStep, _showCategory, _isPassed, _isFeeding;
    private double? _progress;

    public bool IsFirstStep { get => _isFirstStep; set => Set(ref _isFirstStep, value); }
    public bool IsLastStep { get => _isLastStep; set => Set(ref _isLastStep, value); }
    /// <summary>First task of its category: shows the subtle section label above it.</summary>
    public bool ShowCategory { get => _showCategory; set => Set(ref _showCategory, value); }
    /// <summary>The run has moved past this step: its outgoing connector is lit.</summary>
    public bool IsPassed { get => _isPassed; set { if (Set(ref _isPassed, value)) Raise(nameof(TopLit)); } }
    /// <summary>The connector arriving at this step is lit (the run reached it).</summary>
    public bool TopLit => _isPassed || _status is RunStatus.Running or RunStatus.Succeeded or RunStatus.Failed or RunStatus.Cancelled;
    /// <summary>The next step is running: light flows along this step's outgoing connector.</summary>
    public bool IsFeeding { get => _isFeeding; set => Set(ref _isFeeding, value); }

    /// <summary>0..100 parsed from the tool's progress lines; null while unknown (indeterminate).</summary>
    public double? Progress
    {
        get => _progress;
        set
        {
            if (!Set(ref _progress, value)) return;
            Raise(nameof(ProgressValue)); Raise(nameof(HasProgress)); Raise(nameof(ProgressText));
        }
    }
    public double ProgressValue => _progress ?? 0;
    public bool HasProgress => _progress.HasValue;
    public string ProgressText => _progress is double p ? Loc.Instance.Format("Percent", Math.Round(p)) : "";

    public void CheckAvailability()
    {
        _isAvailable = Availability?.Invoke() ?? true;
        IsChecked = DefaultEnabled && _isAvailable;
        Raise(nameof(IsAvailable));
        Raise(nameof(CanToggle));
        Raise(nameof(ShowUnavailable));
        Raise(nameof(HasLink));
        Raise(nameof(UnavailableReason));
    }
}
