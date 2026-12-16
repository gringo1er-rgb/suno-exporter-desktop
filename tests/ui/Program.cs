using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SunoExporter;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // No real account, filesystem writes to user settings, or network required.
        using var sandbox = new TestFolder();
        typeof(Settings).GetField("_current", BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, new Settings { ExportFolder = sandbox.Folder.FullName });
        var exportOnly = args.Contains("--export-only");
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        builder.AfterSetup(app => Dispatcher.UIThread.Post(async () =>
        {
            var desktop = (IClassicDesktopStyleApplicationLifetime)app.Instance!.ApplicationLifetime!;
            try
            {
                await Run((MainWindow)desktop.MainWindow!, exportOnly);
                desktop.Shutdown(0);
            }
            catch (Exception e) { Console.Error.WriteLine(e); desktop.Shutdown(1); }
        }));
        return builder.StartWithClassicDesktopLifetime(args);
    }

    private sealed class TestFolder : IDisposable
    {
        public DirectoryInfo Folder { get; } = Directory.CreateTempSubdirectory("suno-workspace-test-");
        public void Dispose() => Folder.Delete(recursive: true);
    }

    private static async Task Run(MainWindow window, bool exportOnly)
    {
        var combo = window.FindControl<ComboBox>("workspaceBox")!;
        var tabs = window.FindControl<TabControl>("tabs")!;
        var list = window.FindControl<ListBox>("clipList")!;
        var workspaces = Field<List<SunoApi.Workspace>>(window, "_workspaces");
        var cache = Field<Dictionary<string, List<SunoApi.Clip>>>(window, "_clipsByWs");
        var finished = Field<HashSet<string>>(window, "_finishedWorkspaces");
        foreach (var (id, count) in new[] { ("grand", 2301), ("petit", 7), ("vide", 0) })
        {
            workspaces.Add(new(id, id, count));
            cache[id] = Enumerable.Range(0, count).Select(i =>
                new SunoApi.Clip($"{id}-{i}", $"Titre {id} {i}", "Test", "", "", 42, "", "", "", "", id)).ToList();
            finished.Add(id);
        }
        combo.ItemsSource = workspaces.Select(ws => ws.Name).ToList();
        tabs.SelectedIndex = 0;
        await Select(0);
        if (exportOnly)
        {
            var checkbox = list.GetVisualDescendants().OfType<CheckBox>().First();
            checkbox.IsChecked = true;
            var export = window.FindControl<Button>("btnExport")!;
            if (!export.IsEnabled) throw new InvalidOperationException("L’export ne se déclenche pas.");
            export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(350);
            var job = Field<JobProgress>(window, "_job");
            if (job.Running || job.Total != 1 || job.Errors.Count != 1 ||
                !job.Errors[0].Contains("Non connecté à Suno") || list.Items.Count != 2301)
                throw new InvalidOperationException("La fin d’un export sans session doit conserver les titres et afficher une erreur.");
            Console.WriteLine("PASS: la fin d’un export sans session conserve les titres et signale l’erreur.");
            return;
        }
        await Select(1); // The original crash: reset a populated, realized list by changing workspaces.
        for (int i = 0; i < 10; i++)
        {
            await Select(0);
            list.SelectedIndex = 1200;
            list.ScrollIntoView(list.Items[1200]!);
            await Task.Delay(45);
            await Select(1);
            await Select(2);
        }
        Console.WriteLine("PASS: passage répété du grand espace défilé à un espace court ou vide.");

        async Task Select(int index)
        {
            combo.SelectedIndex = index;
            await Task.Delay(50);
            var ws = workspaces[index];
            if (list.Items.Count != ws.ClipCount || list.Items.Cast<SunoApi.Clip>().Any(clip => clip.WorkspaceId != ws.Id))
                throw new InvalidOperationException($"Titres incohérents après sélection de {ws.Id}.");
            var realized = list.GetVisualDescendants().OfType<ListBoxItem>().ToArray();
            if (ws.ClipCount > 0 && realized.Length == 0) throw new InvalidOperationException("Aucune ligne affichée.");
            if (index == 0 && realized.Length >= 100) throw new InvalidOperationException("Liste non virtualisée.");
        }
    }

    private static T Field<T>(MainWindow window, string name) =>
        (T)typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
}
