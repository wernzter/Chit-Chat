using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ChitChat.Core;
using ChitChat.Speech;

namespace ChitChat.App.Views;

/// <summary>Sets up and selects the local speech model used for dictation.</summary>
public sealed class SpeechSettingsView : UserControl
{
    private readonly AppSettings _settings;
    private readonly SpeechModelInstaller _installer = new();
    private readonly ModelRow[] _rows;
    private readonly TextBox _path = new() { Watermark = "Full path to a model folder" };
    private readonly TextBlock _modelStatus = ViewKit.Note(string.Empty);
    private readonly TextBlock _downloadStatus = ViewKit.Note(string.Empty);
    private readonly ProgressBar _meter = new() { Minimum = 0, Maximum = 100, IsVisible = false };
    private readonly Button _cancel = new() { Content = "Cancel download", IsVisible = false };
    private readonly Button _browse = new() { Content = "Browse…" };
    private readonly Button _useFolder = new() { Content = "Use this folder" };
    private readonly Button _automatic = new() { Content = "Use automatic location" };
    private CancellationTokenSource? _downloadCancellation;
    private Window? _owner;

    /// <summary>Creates the speech settings for the current desktop session.</summary>
    /// <param name="settings">The user's persistent preferences.</param>
    public SpeechSettingsView(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _rows =
        [
            CreateRow(SpeechModelVariant.English, "Parakeet v2", "English only. Transcribes when you finish."),
            CreateRow(SpeechModelVariant.Multilingual, "Parakeet v3",
                "25 European languages, including English. Transcribes when you finish."),
            CreateRow(SpeechModelVariant.StreamingEnglish, "Zipformer", "English only. Shows words live as you speak."),
        ];
        AutomationProperties.SetName(_path, "Local Parakeet model folder");
        AutomationProperties.SetName(_meter, "Model download progress");
        AutomationProperties.SetLiveSetting(_modelStatus, AutomationLiveSetting.Polite);
        _downloadStatus.IsVisible = false;

        _cancel.Click += (_, _) => _downloadCancellation?.Cancel();
        _browse.Click += async (_, _) => await BrowseAsync();
        _useFolder.Click += (_, _) => SelectFolder(_path.Text?.Trim());
        _automatic.Click += (_, _) => SelectFolder(null, automatic: true);

        var models = ViewKit.Section("Speech models", _modelStatus);
        var list = (StackPanel)models.Child!;
        foreach (var row in _rows) list.Children.AddRange([ViewKit.Rule(), row.View]);
        list.Children.AddRange([_meter, _downloadStatus, _cancel,
            ViewKit.Rule(), ViewKit.Caption("Speech stays on this PC. Models are downloaded from Hugging Face.")]);
        Content = ViewKit.Column(models,
            ViewKit.Section("Your own Parakeet folder",
                ViewKit.Caption("Choose a folder containing the encoder, decoder, joiner, and tokens files."),
                ViewKit.Split(_path, _browse), ViewKit.Row(_useFolder, _automatic)));

        RefreshModels();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is Window owner && !ReferenceEquals(_owner, owner))
        {
            if (_owner is not null) _owner.Closed -= OwnerClosed;
            _owner = owner;
            _owner.Closed += OwnerClosed;
        }
        _settings.Changed += OnSettingsChanged;
        RefreshModels();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _settings.Changed -= OnSettingsChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnSettingsChanged(object? sender, EventArgs args) => RefreshModels();

    private ModelRow CreateRow(SpeechModelVariant variant, string name, string description)
    {
        var use = ViewKit.Action("Use", () => UseModel(variant));
        var download = new Button { Content = "Download" };
        download.Click += async (_, _) => await DownloadModelAsync(variant, name);
        var delete = ViewKit.Action("Delete", () => ConfirmDelete(variant, name));
        AutomationProperties.SetName(use, $"Use {name}");
        AutomationProperties.SetName(download, $"Download {name}");
        AutomationProperties.SetName(delete, $"Delete {name}");
        var inUse = new TextBlock { Text = "In use", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        inUse.Classes.Add("accent");

        var state = ViewKit.Caption(string.Empty);
        var text = ViewKit.Column(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold }, ViewKit.Note(description), state);
        text.Spacing = 3;
        var actions = ViewKit.Row(inUse, delete, use, download);
        actions.VerticalAlignment = VerticalAlignment.Center;
        return new ModelRow(variant, name, ViewKit.Split(text, actions), state, inUse, use, download, delete);
    }

    private void RefreshModels()
    {
        var settings = _settings.Data;
        var folder = settings.UseStreamingSpeech ? ZipformerTranscriber.Locate()
                                                 : settings.ModelDirectory ?? ParakeetTranscriber.Locate();
        var ready = folder is not null && (settings.UseStreamingSpeech || ParakeetTranscriber.IsComplete(folder));
        ModelRow? active = null;
        foreach (var row in _rows)
        {
            var inUse = ready && SpeechModelInstaller.IsComplete(folder, row.Variant);
            var installed = inUse || SpeechModelInstaller.Locate(row.Variant) is not null;
            if (inUse) active = row;
            var size = SpeechModelInstaller.DownloadSize(row.Variant) / 1_000_000d;
            row.State.Text = string.Create(CultureInfo.CurrentCulture,
                $"{size:N0} MB · {(installed ? "Installed" : "Not installed")}");
            row.InUse.IsVisible = inUse;
            row.Use.IsVisible = installed && !inUse;
            row.Download.IsVisible = !installed;
            row.Delete.IsVisible = CanDelete(row.Variant, inUse);
        }

        _path.Text = settings.ModelDirectory is { } custom && !ParakeetTranscriber.DefaultSearchPaths().Any(path => SamePath(path, custom))
            ? custom : null;
        _modelStatus.Text = ready
            ? active is null ? $"Ready. Using the Parakeet model in {folder}." : $"Ready. Using {active.Name}."
            : settings.UseStreamingSpeech ? "Zipformer is selected but not installed. Download it or use another model."
            : settings.ModelDirectory is null ? "Download a model to start dictating."
            : "The selected model folder is missing files. Choose another model or folder.";
    }

    private static bool CanDelete(SpeechModelVariant variant, bool inUse) =>
        !inUse && SpeechModelInstaller.IsComplete(SpeechModelInstaller.InstalledModelPath(variant), variant);

    private static bool SamePath(string first, string second) => string.Equals(
        Path.TrimEndingDirectorySeparator(first), Path.TrimEndingDirectorySeparator(second), StringComparison.OrdinalIgnoreCase);

    private bool UseModel(SpeechModelVariant variant) => variant == SpeechModelVariant.StreamingEnglish
        ? SaveStreaming() : SelectFolder(SpeechModelInstaller.Locate(variant));

    private void ConfirmDelete(SpeechModelVariant variant, string name)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var dialog = new Window
        {
            Title = $"Delete {name}", Width = 420, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        dialog.Classes.Add("workspace");
        var cancel = ViewKit.Action("Cancel", dialog.Close);
        cancel.IsCancel = true;
        var buttons = ViewKit.Row(cancel, ViewKit.Action("Delete model", () =>
        {
            dialog.Close();
            DeleteModel(variant, name);
        }));
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var form = ViewKit.Column(ViewKit.Heading($"Delete {name}?"),
            ViewKit.Note("You can download it again later."), buttons);
        form.Margin = new Thickness(ViewKit.Inset);
        dialog.Content = form;
        _ = dialog.ShowDialog(owner);
    }

    private void DeleteModel(SpeechModelVariant variant, string name)
    {
        // The tray menu can switch models while the confirmation is open.
        RefreshModels();
        if (_downloadCancellation is not null || !_rows.Single(row => row.Variant == variant).Delete.IsVisible) return;
        try
        {
            _installer.Delete(variant);
            if (_settings.Data.ModelDirectory is { } selected && SamePath(selected, SpeechModelInstaller.InstalledModelPath(variant)))
                _settings.Update(_settings.Data with { ModelDirectory = null });
            ShowDownloadStatus($"{name} was deleted.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowDownloadStatus($"{name} could not be deleted completely. Restart Chit-Chat and try again.");
        }
        RefreshModels();
    }

    private void ShowDownloadStatus(string message)
    {
        _downloadStatus.Text = message;
        _downloadStatus.IsVisible = message.Length > 0;
    }

    private bool SaveStreaming()
    {
        try
        {
            _settings.Update(_settings.Data with { UseStreamingSpeech = true });
            RefreshModels();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _modelStatus.Text = "Chit-Chat could not save the selected speech model.";
            return false;
        }
    }

    private bool SelectFolder(string? folder, bool automatic = false)
    {
        if (!automatic && (string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) ||
                           !ParakeetTranscriber.IsComplete(folder)))
        {
            _modelStatus.Text = "Choose an absolute folder path containing all four model files.";
            return false;
        }

        try
        {
            _settings.Update(_settings.Data with { ModelDirectory = folder, UseStreamingSpeech = false });
            RefreshModels();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _modelStatus.Text = "The selected model folder could not be saved. Please try again.";
            return false;
        }
    }

    private async Task BrowseAsync()
    {
        if (_downloadCancellation is not null) return;
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanPickFolder)
        {
            _modelStatus.Text = "Enter the full model folder path and select Use this folder.";
            return;
        }

        SetInputEnabled(false);
        try
        {
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select the Parakeet model folder",
                AllowMultiple = false,
            });
            using var folder = folders.Count == 0 ? null : folders[0];
            if (folder is not null) SelectFolder(folder.TryGetLocalPath());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or PlatformNotSupportedException)
        {
            _modelStatus.Text = "The folder picker could not open. Enter the model folder path directly.";
        }
        finally { SetInputEnabled(true); }
    }

    private async Task DownloadModelAsync(SpeechModelVariant variant, string name)
    {
        if (_downloadCancellation is not null) return;
        using var cancellation = new CancellationTokenSource();
        _downloadCancellation = cancellation;
        SetInputEnabled(false);
        _cancel.IsVisible = true;
        _meter.Value = 0;
        _meter.IsVisible = true;
        ShowDownloadStatus($"Preparing to download {name}…");
        var progress = new Progress<SpeechModelProgress>(value =>
        {
            if (!ReferenceEquals(cancellation, _downloadCancellation) || cancellation.IsCancellationRequested) return;
            _meter.Value = value.DownloadedBytes / (double)value.TotalBytes * 100;
            ShowDownloadStatus(string.Create(CultureInfo.CurrentCulture,
                $"Downloading {name}: {value.DownloadedBytes / 1_000_000d:N0} of {value.TotalBytes / 1_000_000d:N0} MB"));
        });

        try
        {
            await _installer.InstallAsync(variant, progress, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            ShowDownloadStatus(UseModel(variant) ? $"{name} is installed and in use."
                                                 : $"{name} is installed. Select Use to switch to it.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            ShowDownloadStatus("Download canceled.");
        }
        catch (OperationCanceledException)
        {
            ShowDownloadStatus("The download timed out. Check your connection and try again.");
        }
        catch (HttpRequestException)
        {
            ShowDownloadStatus("The model download failed. Check your network connection and try again.");
        }
        catch (InvalidDataException)
        {
            ShowDownloadStatus("The model files could not be verified. Please try the download again.");
        }
        catch (IOException)
        {
            ShowDownloadStatus("Could not install the model. Check disk space or choose an existing model folder.");
        }
        catch (UnauthorizedAccessException)
        {
            ShowDownloadStatus("Chit-Chat could not write to the model library.");
        }
        finally
        {
            _downloadCancellation = null;
            _cancel.IsVisible = false;
            _meter.IsVisible = false;
            SetInputEnabled(true);
            RefreshModels();
        }
    }

    private void SetInputEnabled(bool enabled)
    {
        foreach (var row in _rows) row.Use.IsEnabled = row.Download.IsEnabled = row.Delete.IsEnabled = enabled;
        _path.IsEnabled = enabled;
        _browse.IsEnabled = enabled;
        _useFolder.IsEnabled = enabled;
        _automatic.IsEnabled = enabled;
    }

    private void OwnerClosed(object? sender, EventArgs e)
    {
        _downloadCancellation?.Cancel();
        if (_owner is not null) _owner.Closed -= OwnerClosed;
        _owner = null;
    }

    private sealed record ModelRow(SpeechModelVariant Variant, string Name, Control View, TextBlock State,
                                   TextBlock InUse, Button Use, Button Download, Button Delete);
}
