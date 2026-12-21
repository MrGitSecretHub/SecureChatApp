using SecureChat.App.Services;
using Microsoft.Maui.Controls.Shapes;

namespace SecureChat.App.Views;

/// <summary>
/// Полноэкранный просмотр истории аватаров: круглый кадр с фрагментом аватара,
/// стрелки/свайпы для перелистывания и счётчик. Старые записи истории, сохранённые
/// до обрезки, показываются вписанными в круг, а не полным прямоугольным снимком.
/// </summary>
public sealed class AvatarViewerPage : ContentPage
{
    private const double FrameSize = 300;

    private readonly IReadOnlyList<string> _avatars;
    private int _index;
    private readonly Image _image;
    private readonly Label _counter;
    private readonly Button _prev;
    private readonly Button _next;

    public AvatarViewerPage(IReadOnlyList<string> avatars, int index = 0)
    {
        _avatars = avatars ?? Array.Empty<string>();
        _index = _avatars.Count == 0 ? 0 : Math.Clamp(index, 0, _avatars.Count - 1);
        BackgroundColor = Colors.Black;
        Shell.SetNavBarIsVisible(this, false);
        NavigationPage.SetHasNavigationBar(this, false);

        _image = new Image
        {
            Aspect = Aspect.AspectFill,
            WidthRequest = FrameSize,
            HeightRequest = FrameSize,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            InputTransparent = true
        };

        var frame = new Border
        {
            WidthRequest = FrameSize,
            HeightRequest = FrameSize,
            Padding = 0,
            BackgroundColor = Color.FromArgb("#111827"),
            Stroke = Color.FromArgb("#40FFFFFF"),
            StrokeThickness = 2,
            StrokeShape = new RoundRectangle { CornerRadius = FrameSize / 2 },
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            Content = _image
        };
        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, _) => await Navigation.PopAsync();
        frame.GestureRecognizers.Add(tap);
        var swipeRight = new SwipeGestureRecognizer { Direction = SwipeDirection.Right };
        swipeRight.Swiped += (_, _) => Show(_index - 1);
        frame.GestureRecognizers.Add(swipeRight);
        var swipeLeft = new SwipeGestureRecognizer { Direction = SwipeDirection.Left };
        swipeLeft.Swiped += (_, _) => Show(_index + 1);
        frame.GestureRecognizers.Add(swipeLeft);

        _counter = new Label
        {
            TextColor = Color.FromArgb("#B3FFFFFF"),
            FontSize = 13,
            HorizontalOptions = LayoutOptions.Center
        };
        _prev = new Button
        {
            Text = "‹",
            FontSize = 34,
            BackgroundColor = Color.FromArgb("#55FFFFFF"),
            TextColor = Colors.White,
            WidthRequest = 46,
            HeightRequest = 46,
            CornerRadius = 23,
            Padding = 0,
            VerticalOptions = LayoutOptions.Center
        };
        _prev.Clicked += (_, _) => Show(_index - 1);
        _next = new Button
        {
            Text = "›",
            FontSize = 34,
            BackgroundColor = Color.FromArgb("#55FFFFFF"),
            TextColor = Colors.White,
            WidthRequest = 46,
            HeightRequest = 46,
            CornerRadius = 23,
            Padding = 0,
            VerticalOptions = LayoutOptions.Center
        };
        _next.Clicked += (_, _) => Show(_index + 1);

        var close = new Button
        {
            ImageSource = "icon_close_light.png",
            BackgroundColor = Color.FromArgb("#55FFFFFF"),
            WidthRequest = 42,
            HeightRequest = 42,
            CornerRadius = 21,
            Padding = 10,
            HorizontalOptions = LayoutOptions.End,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(0, 12, 16, 0)
        };
        close.Clicked += async (_, _) => await Navigation.PopAsync();

        Content = new Grid
        {
            BackgroundColor = Colors.Black,
            Children =
            {
                new BoxView
                {
                    Color = Colors.Black,
                    HorizontalOptions = LayoutOptions.Fill,
                    VerticalOptions = LayoutOptions.Fill
                },
                frame,
                new HorizontalStackLayout
                {
                    Spacing = 12,
                    HorizontalOptions = LayoutOptions.Center,
                    VerticalOptions = LayoutOptions.End,
                    Margin = new Thickness(0, 0, 0, 48),
                    Children = { _prev, _counter, _next }
                },
                close
            }
        };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Show(_index);
    }

    private void Show(int index)
    {
        if (_avatars.Count == 0) return;
        _index = (index + _avatars.Count) % _avatars.Count;
        try
        {
            var bytes = Convert.FromBase64String(_avatars[_index]);
            _image.Source = SafeImageSource.FromStream(() => new MemoryStream(bytes));
        }
        catch
        {
            // Повреждённая запись — остаётся пустой круг.
        }

        var many = _avatars.Count > 1;
        _prev.IsVisible = many;
        _next.IsVisible = many;
        _counter.IsVisible = many;
        _counter.Text = $"{_index + 1} / {_avatars.Count}";
    }
}
