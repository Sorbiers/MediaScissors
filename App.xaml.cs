namespace AudioCutter;

public partial class App : System.Windows.Application
{
    public static string DisplayVersion => typeof(App).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "";
    public string[] StartupArguments { get; private set; } = [];

    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        StartupArguments = e.Args;
        base.OnStartup(e);
    }
}
