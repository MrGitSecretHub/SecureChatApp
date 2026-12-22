using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// Модальный редактор фото перед отправкой: поворот, отражение, яркость,
/// выбор размера и качества. Предпросмотр обновляется в фоне с дебаунсом
/// и счётчиком поколений, применяется полный рендер вне UI-потока.
/// </summary>
public partial class ImageEditorPage : ContentPage
{
    private const int PreviewMaxSide = 720;
    private const int DebounceMs = 180;
    private static readonly int[] OutputSides = { 0, 2560, 1600, 1080 };
    private static readonly int[] Qualities = { 90, 80, 70 };

    private readonly TaskCompletionSource<ImageEditResult?> _completion = new();
    private readonly string _fileName;
    private PreparedImageEdit? _source;
    private CancellationTokenSource? _previewCts;
    private int _previewGeneration;
    private int _rotationTurns;
    private int _brightness;
    private int _sizeIndex;
    private int _qualityIndex = 1;
    private bool _flipHorizontal;
    private bool _loaded;
    private bool _completed;
    private bool _applying;
    private bool _suppressEvents;

    private ImageEditorPage(string fileName)
    {
        InitializeComponent();
        _fileName = fileName ?? string.Empty;
        ApplyLocalization();
        InitializePickers();
        UpdateBrightnessLabel();
    }

    /// <summary>
    /// Открывает модальный редактор и возвращает готовый результат либо null при отмене.
    /// Не бросает исключение, если у страницы нет навигации.
    /// </summary>
    public static async Task<ImageEditResult?> ShowAsync(
        INavigation? navigation,
        byte[] data,
        string fileName,
        string contentType)
    {
        if (navigation is null)
        {
            return null;
        }

        ImageEditorPage? page = null;
        try
        {
            page = new ImageEditorPage(fileName);
            await navigation.PushModalAsync(page, animated: true);
        }
        catch
        {
            page?.DisposeSource();
            return null;
        }

        _ = page.LoadSourceAsync(data, fileName, contentType);
        return await page._completion.Task;
    }

    private void ApplyLocalization()
    {
        TitleLabel.Text = Loc.T("image_editor_title", "Редактор фото");
        HintLabel.Text = Loc.T(
            "image_editor_hint",
            "Поверните, отразите или настройте яркость перед отправкой.");
        FileNameLabel.Text = _fileName;
        RotateLeftButton.Text = Loc.T("image_editor_rotate_left", "Влево");
        RotateRightButton.Text = Loc.T("image_editor_rotate_right", "Вправо");
        FlipButton.Text = Loc.T("image_editor_flip", "Отразить");
        BrightnessTitleLabel.Text = Loc.T("image_editor_brightness", "Яркость");
        SizeTitleLabel.Text = Loc.T("image_editor_size", "Размер");
        QualityTitleLabel.Text = Loc.T("image_editor_quality", "Качество");
        ResetButton.Text = Loc.T("image_editor_reset", "Сбросить");
        CancelButton.Text = Loc.T("image_editor_cancel", "Отмена");
        ApplyButton.Text = Loc.T("image_editor_apply", "Применить");
        ErrorLabel.Text = Loc.T(
            "image_editor_error_unsupported",
            "Не удалось открыть изображение. GIF, анимация и неподдерживаемые форматы не редактируются.");
    }

    private void InitializePickers()
    {
        _suppressEvents = true;
        try
        {
            SizePicker.ItemsSource = new[]
            {
                Loc.T("image_editor_size_original", "Оригинал"),
                "2560 px",
                "1600 px",
                "1080 px"
            };
            QualityPicker.ItemsSource = new[] { "90%", "80%", "70%" };
            _sizeIndex = 0;
            _qualityIndex = 1;
            SizePicker.SelectedIndex = _sizeIndex;
            QualityPicker.SelectedIndex = _qualityIndex;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private async Task LoadSourceAsync(byte[] data, string fileName, string contentType)
    {
        SetBusy(true, Loc.T("image_editor_loading", "Открытие…"));
        PreparedImageEdit? source = null;
        try
        {
            source = await Task.Run(() => ImageEditProcessor.Prepare(data, fileName, contentType));
            if (_completed)
            {
                DisposeInBackground(source);
                source = null;
                return;
            }

            if (source is null)
            {
                ShowLoadError();
                return;
            }

            _source = source;
            source = null;
            _loaded = true;
            ErrorLabel.IsVisible = false;
            ControlsPanel.IsEnabled = true;
            ResetButton.IsEnabled = true;
            ApplyButton.IsEnabled = true;
            SetBusy(false, null);
            UpdateOutputInfo();
            SchedulePreview(immediate: true);
        }
        catch
        {
            if (!_completed)
            {
                ShowLoadError();
            }
        }
        finally
        {
            if (source is not null)
            {
                DisposeInBackground(source);
            }
        }
    }

    private void ShowLoadError()
    {
        _loaded = false;
        DisposeSource();
        ControlsPanel.IsEnabled = false;
        ResetButton.IsEnabled = false;
        ApplyButton.IsEnabled = false;
        ErrorLabel.Text = Loc.T(
            "image_editor_error_unsupported",
            "Не удалось открыть изображение. GIF, анимация и неподдерживаемые форматы не редактируются.");
        ErrorLabel.IsVisible = true;
        SetBusy(false, null);
    }

    private void SetBusy(bool busy, string? text)
    {
        BusyIndicator.IsRunning = busy;
        BusyIndicator.IsVisible = busy;
        BusyLabel.IsVisible = busy && !string.IsNullOrEmpty(text);
        BusyLabel.Text = text ?? string.Empty;
    }

    private ImageEditOptions BuildOptions()
    {
        var side = OutputSides[Math.Clamp(_sizeIndex, 0, OutputSides.Length - 1)];
        var quality = Qualities[Math.Clamp(_qualityIndex, 0, Qualities.Length - 1)];
        return new ImageEditOptions(_rotationTurns, _flipHorizontal, _brightness, side, quality);
    }

    private void SchedulePreview(bool immediate = false)
    {
        if (!_loaded || _completed || _applying || _source is null)
        {
            return;
        }

        var generation = Interlocked.Increment(ref _previewGeneration);
        _previewCts?.Cancel();
        var cts = new CancellationTokenSource();
        _previewCts = cts;
        var options = BuildOptions();
        _ = RenderPreviewAsync(generation, options, cts.Token, immediate);
    }

    private async Task RenderPreviewAsync(
        int generation,
        ImageEditOptions options,
        CancellationToken token,
        bool immediate)
    {
        try
        {
            if (!immediate)
            {
                await Task.Delay(DebounceMs, token);
            }

            if (token.IsCancellationRequested ||
                generation != Volatile.Read(ref _previewGeneration) ||
                _completed)
            {
                return;
            }

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (!_completed && generation == Volatile.Read(ref _previewGeneration))
                {
                    SetBusy(true, Loc.T("image_editor_updating", "Обновление…"));
                }
            });

            var source = _source;
            if (source is null)
            {
                return;
            }

            var bytes = await Task.Run(
                () => ImageEditProcessor.RenderPreview(source, options, PreviewMaxSide),
                token);

            if (token.IsCancellationRequested ||
                generation != Volatile.Read(ref _previewGeneration) ||
                _completed)
            {
                return;
            }

            if (bytes is null || bytes.Length == 0)
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    if (!_completed && generation == Volatile.Read(ref _previewGeneration))
                    {
                        SetBusy(false, null);
                        ErrorLabel.Text = Loc.T(
                            "image_editor_error_preview",
                            "Не удалось обновить предпросмотр.");
                        ErrorLabel.IsVisible = true;
                    }
                });
                return;
            }

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (_completed || generation != Volatile.Read(ref _previewGeneration))
                {
                    return;
                }

                PreviewImage.Source = SafeImageSource.FromBytes(bytes);
                ErrorLabel.IsVisible = false;
                SetBusy(false, null);
                UpdateOutputInfo();
            });
        }
        catch (OperationCanceledException)
        {
            // Устаревший предпросмотр отменён более новым изменением.
        }
        catch
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (!_completed && generation == Volatile.Read(ref _previewGeneration))
                {
                    SetBusy(false, null);
                }
            });
        }
    }

    private void UpdateOutputInfo()
    {
        var source = _source;
        if (source is null)
        {
            OutputInfoLabel.Text = string.Empty;
            return;
        }

        var width = source.Width;
        var height = source.Height;
        if ((_rotationTurns & 1) == 1)
        {
            (width, height) = (height, width);
        }

        var side = OutputSides[Math.Clamp(_sizeIndex, 0, OutputSides.Length - 1)];
        var scale = side > 0 ? Math.Min(1.0, side / (double)Math.Max(width, height)) : 1.0;
        var outWidth = Math.Max(1, (int)Math.Round(width * scale));
        var outHeight = Math.Max(1, (int)Math.Round(height * scale));
        var quality = Qualities[Math.Clamp(_qualityIndex, 0, Qualities.Length - 1)];
        OutputInfoLabel.Text = string.Format(
            Loc.T("image_editor_output_info", "Результат: {0} × {1} · {2} · {3}%"),
            outWidth,
            outHeight,
            source.FormatName,
            quality);
    }

    private void UpdateBrightnessLabel()
    {
        BrightnessValueLabel.Text = _brightness > 0 ? $"+{_brightness}" : _brightness.ToString();
    }

    private void OnCloseClicked(object? sender, EventArgs e) => Complete(null);

    private void OnCancelClicked(object? sender, EventArgs e) => Complete(null);

    protected override bool OnBackButtonPressed()
    {
        Complete(null);
        return true;
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        if (!_completed)
        {
            _completed = true;
            _previewGeneration++;
            _previewCts?.Cancel();
            DisposeSource();
            _completion.TrySetResult(null);
        }
        else
        {
            _previewCts?.Cancel();
            DisposeSource();
        }
    }

    private void OnRotateLeftClicked(object? sender, EventArgs e)
    {
        if (!_loaded || _completed || _applying)
        {
            return;
        }

        _rotationTurns = (_rotationTurns + 3) % 4;
        UpdateOutputInfo();
        SchedulePreview();
    }

    private void OnRotateRightClicked(object? sender, EventArgs e)
    {
        if (!_loaded || _completed || _applying)
        {
            return;
        }

        _rotationTurns = (_rotationTurns + 1) % 4;
        UpdateOutputInfo();
        SchedulePreview();
    }

    private void OnFlipClicked(object? sender, EventArgs e)
    {
        if (!_loaded || _completed || _applying)
        {
            return;
        }

        _flipHorizontal = !_flipHorizontal;
        SchedulePreview();
    }

    private void OnBrightnessChanged(object? sender, ValueChangedEventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        _brightness = Math.Clamp((int)Math.Round(e.NewValue), -100, 100);
        UpdateBrightnessLabel();
        if (!_loaded || _completed || _applying)
        {
            return;
        }

        SchedulePreview();
    }

    private void OnSizeChanged(object? sender, EventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        var index = SizePicker.SelectedIndex;
        if (index < 0 || index >= OutputSides.Length)
        {
            return;
        }

        _sizeIndex = index;
        if (!_loaded || _completed || _applying)
        {
            return;
        }

        UpdateOutputInfo();
        SchedulePreview();
    }

    private void OnQualityChanged(object? sender, EventArgs e)
    {
        if (_suppressEvents)
        {
            return;
        }

        var index = QualityPicker.SelectedIndex;
        if (index < 0 || index >= Qualities.Length)
        {
            return;
        }

        _qualityIndex = index;
        if (!_loaded || _completed || _applying)
        {
            return;
        }

        UpdateOutputInfo();
        SchedulePreview();
    }

    private void OnResetClicked(object? sender, EventArgs e)
    {
        if (!_loaded || _completed || _applying)
        {
            return;
        }

        _suppressEvents = true;
        try
        {
            _rotationTurns = 0;
            _flipHorizontal = false;
            _brightness = 0;
            _sizeIndex = 0;
            _qualityIndex = 1;
            BrightnessSlider.Value = 0;
            SizePicker.SelectedIndex = _sizeIndex;
            QualityPicker.SelectedIndex = _qualityIndex;
        }
        finally
        {
            _suppressEvents = false;
        }

        UpdateBrightnessLabel();
        UpdateOutputInfo();
        SchedulePreview();
    }

    private async void OnApplyClicked(object? sender, EventArgs e)
    {
        if (_completed || _applying || !_loaded || _source is null)
        {
            return;
        }

        _applying = true;
        _previewGeneration++;
        _previewCts?.Cancel();
        var source = _source;
        var options = BuildOptions();
        ControlsPanel.IsEnabled = false;
        ResetButton.IsEnabled = false;
        ApplyButton.IsEnabled = false;
        ErrorLabel.IsVisible = false;
        SetBusy(true, Loc.T("image_editor_saving", "Сохранение…"));

        try
        {
            var result = await Task.Run(() => ImageEditProcessor.Render(source, options));
            if (_completed)
            {
                return;
            }

            if (result is null || result.Data.Length == 0)
            {
                ErrorLabel.Text = Loc.T(
                    "image_editor_error_apply",
                    "Не удалось сохранить изменения. Попробуйте другой формат или размер.");
                ErrorLabel.IsVisible = true;
                ControlsPanel.IsEnabled = true;
                ResetButton.IsEnabled = true;
                ApplyButton.IsEnabled = true;
                SetBusy(false, null);
                return;
            }

            Complete(result);
        }
        catch
        {
            if (!_completed)
            {
                ErrorLabel.Text = Loc.T(
                    "image_editor_error_apply",
                    "Не удалось сохранить изменения. Попробуйте другой формат или размер.");
                ErrorLabel.IsVisible = true;
                ControlsPanel.IsEnabled = true;
                ResetButton.IsEnabled = true;
                ApplyButton.IsEnabled = true;
                SetBusy(false, null);
            }
        }
        finally
        {
            _applying = false;
        }
    }

    private void Complete(ImageEditResult? result)
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        _previewGeneration++;
        _previewCts?.Cancel();
        _ = FinishAsync(result);
    }

    private async Task FinishAsync(ImageEditResult? result)
    {
        try
        {
            if (Navigation.ModalStack.Contains(this))
            {
                await Navigation.PopModalAsync(animated: true);
            }
        }
        catch
        {
            // Страница уже могла быть закрыта системной кнопкой «Назад».
        }
        finally
        {
            DisposeSource();
            _completion.TrySetResult(result);
        }
    }

    private void DisposeSource()
    {
        var source = Interlocked.Exchange(ref _source, null);
        DisposeInBackground(source);
    }

    private static void DisposeInBackground(PreparedImageEdit? source)
    {
        if (source is not null)
        {
            _ = Task.Run(() => source.Dispose());
        }
    }
}
