namespace AudioCutter;

public partial class App : System.Windows.Application
{
    public string[] StartupArguments { get; private set; } = [];

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        StartupArguments = e.Args;
        base.OnStartup(e);
    }
}
