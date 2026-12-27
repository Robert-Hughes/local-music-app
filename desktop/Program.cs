using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Dispatching;
using WinRT;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;

namespace LocalMusic.Desktop;
internal static class Program
{
    internal static string? Argument(string name)
    {
        var args=Environment.GetCommandLineArgs();
        int i=Array.IndexOf(args,name);
        return i>=0&&i<args.Length-1?args[i+1]:null;
    }
    [STAThread]
    public static void Main()
    {
        ComWrappersSupport.InitializeComWrappers();
        Application.Start(ignored =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new LocalMusicApp();
        });
    }
}
internal sealed class LocalMusicApp : Application, IXamlMetadataProvider
{
    private Window? window;
    private readonly XamlControlsXamlMetaDataProvider provider=new();
    IXamlType? IXamlMetadataProvider.GetXamlType(string name)=>provider.GetXamlType(name);
    IXamlType? IXamlMetadataProvider.GetXamlType(Type type)=>provider.GetXamlType(type);
    XmlnsDefinition[] IXamlMetadataProvider.GetXmlnsDefinitions()=>provider.GetXmlnsDefinitions();
    public LocalMusicApp()
    {
        RequestedTheme=ApplicationTheme.Light;

    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Resources.MergedDictionaries.Add(new XamlControlsResources());
            var state=new AppState(Program.Argument("--state-dir"));
            UnhandledException+=(_,e)=>{try{File.AppendAllText(Path.Combine(state.DirectoryPath,"errors.log"),$"{DateTime.Now:O} {e.Exception}\n");}catch{}};
            window=new MainWindow(state,Program.Argument("--library"),Program.Argument("--smoke-log"),Program.Argument("--scan-report"));
            window.Activate();
        }
        catch(Exception ex)
        {
            string path=Path.Combine(Path.GetTempPath(),"LocalMusic-startup-error.log");
            File.WriteAllText(path,ex.ToString());
            throw;
        }
    }
}