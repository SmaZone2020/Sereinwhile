namespace NativeWindowProbe;

public partial class App : Application
{
    public const string WindowTitle = "Sereinwhile SW-0005 Native Window Probe";

    public App()
    {
        InitializeComponent();
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        return new Window(new ContentPage())
        {
            Title = WindowTitle,
        };
    }
}
