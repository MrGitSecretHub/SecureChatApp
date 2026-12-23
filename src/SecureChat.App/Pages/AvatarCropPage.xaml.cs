using SecureChat.App.Services;

namespace SecureChat.App.Pages;

/// <summary>
/// Выбор важного фрагмента для аватара: фото перетаскивается внутри круглого
/// окна, масштабируется щипком или ползунком. На выходе — квадратный кадр 512×512.
/// </summary>
public partial class AvatarCropPage : ContentPage
{
    private const double MinScale = 1.0;
    private const double MaxScale = 3.0;
    private const double ViewSize = 280.0;

    private readonly PreparedAvatarCrop _source;
    private readonly TaskCompletionSource<byte[]?> _completion = new();
    private readonly double _baseScale;
    private bool _ready;
    private bool _completed;
    private bool _syncingSlider;
    private double _scale = 1.0;
    private double _tx;
    private double _ty;
    private double _panStartX;
    private double _panStartY;

    private AvatarCropPage(PreparedAvatarCrop source)
    {
        InitializeComponent();
        _source = source;
        _baseScale = ViewSize / Math.Min(source.Width, source.Height);
        CropImage.WidthRequest = source.Width * _baseScale;
        CropImage.HeightRequest = source.Height * _baseScale;
        CropImage.Source = SafeImageSource.FromBytes(source.JpegBytes);
        _ready = true;
        ApplyTransform();
    }

    /// <summary>Показывает выбор фрагмента и возвращает готовый JPEG 512×512 или null при отмене.</summary>
    public static async Task<byte[]?> ShowAsync(INavigation navigation, byte[] originalBytes)
    {
        var prepared = await Task.Run(() => AvatarCropProcessor.Prepare(originalBytes));
        if (prepared is null)
        {
            throw new InvalidOperationException(
                Loc.T("avatar_crop_failed", "Не удалось открыть изображение."));
        }

        var page = new AvatarCropPage(prepared);
        await navigation.PushModalAsync(page, animated: true);
        return await page._completion.Task;
    }

    private void OnCloseClicked(object? sender, EventArgs e) => Complete(null);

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
            _completion.TrySetResult(null);
        }
    }

    private void OnPanUpdated(object? sender, PanUpdatedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }

        switch (e.StatusType)
        {
            case GestureStatus.Started:
                _panStartX = _tx;
                _panStartY = _ty;
                break;
            case GestureStatus.Running:
                _tx = _panStartX + e.TotalX;
                _ty = _panStartY + e.TotalY;
                ApplyTransform();
                break;
            case GestureStatus.Completed:
            case GestureStatus.Canceled:
                ApplyTransform();
                break;
        }
    }

    private void OnPinchUpdated(object? sender, PinchGestureUpdatedEventArgs e)
    {
        if (!_ready || e.Status != GestureStatus.Running)
        {
            return;
        }

        var delta = e.Scale;
        if (double.IsNaN(delta) || double.IsInfinity(delta) || delta <= 0)
        {
            return;
        }

        _scale = Math.Clamp(_scale * delta, MinScale, MaxScale);
        ApplyTransform();
    }

    private void OnZoomChanged(object? sender, ValueChangedEventArgs e)
    {
        if (!_ready || _syncingSlider)
        {
            return;
        }

        _scale = Math.Clamp(e.NewValue, MinScale, MaxScale);
        ApplyTransform();
    }

    private void ApplyTransform()
    {
        if (!_ready)
        {
            return;
        }

        var maxTx = Math.Max(0, (_source.Width * _baseScale * _scale - ViewSize) / 2.0);
        var maxTy = Math.Max(0, (_source.Height * _baseScale * _scale - ViewSize) / 2.0);
        _tx = Math.Clamp(_tx, -maxTx, maxTx);
        _ty = Math.Clamp(_ty, -maxTy, maxTy);

        CropImage.Scale = _scale;
        CropImage.TranslationX = _tx;
        CropImage.TranslationY = _ty;
        ZoomValueLabel.Text = $"{Math.Round(_scale * 100)}%";

        if (Math.Abs(ZoomSlider.Value - _scale) > 0.001)
        {
            _syncingSlider = true;
            try
            {
                ZoomSlider.Value = _scale;
            }
            finally
            {
                _syncingSlider = false;
            }
        }
    }

    private (double X, double Y, double Side) BuildSourceCrop()
    {
        var pixelsPerSource = _baseScale * _scale;
        var centerX = _source.Width / 2.0 - _tx / pixelsPerSource;
        var centerY = _source.Height / 2.0 - _ty / pixelsPerSource;
        var side = Math.Clamp(ViewSize / pixelsPerSource, 1, Math.Min(_source.Width, _source.Height));
        var x = Math.Clamp(centerX - side / 2.0, 0, _source.Width - side);
        var y = Math.Clamp(centerY - side / 2.0, 0, _source.Height - side);
        return (x, y, side);
    }

    private async void OnApplyClicked(object? sender, EventArgs e)
    {
        if (_completed)
        {
            return;
        }

        ApplyButton.IsEnabled = false;
        try
        {
            var crop = BuildSourceCrop();
            var bytes = await Task.Run(() => AvatarCropProcessor.Crop(
                _source.JpegBytes,
                crop.X,
                crop.Y,
                crop.Side));
            if (bytes is null || bytes.Length == 0)
            {
                await DisplayAlert(
                    Loc.T("set_109", "Не удалось сохранить аватар"),
                    Loc.T("avatar_crop_failed", "Не удалось открыть изображение."),
                    Loc.T("common_ok", "OK"));
                return;
            }

            Complete(bytes);
        }
        catch (Exception ex)
        {
            await DisplayAlert(
                Loc.T("set_109", "Не удалось сохранить аватар"),
                ex.Message,
                Loc.T("common_ok", "OK"));
        }
        finally
        {
            if (!_completed)
            {
                ApplyButton.IsEnabled = true;
            }
        }
    }

    private void Complete(byte[]? result)
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        _ = FinishAsync(result);
    }

    private async Task FinishAsync(byte[]? result)
    {
        try
        {
            await Navigation.PopModalAsync(animated: true);
        }
        catch
        {
            // Страница уже могла быть закрыта системной кнопкой «Назад».
        }

        _completion.TrySetResult(result);
    }
}
