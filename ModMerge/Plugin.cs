using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace ModMerge;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface Pi { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IDataManager Data { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private readonly WindowSystem windows = new("ModMerge");
    private readonly MainWindow main;

    public Plugin()
    {
        main = new MainWindow(new Penumbra(Pi));
        windows.AddWindow(main);
        Commands.AddHandler("/modmerge", new CommandInfo((_, _) => main.Toggle()) { HelpMessage = "Open Mod Merge." });
        Pi.UiBuilder.Draw += windows.Draw;
        Pi.UiBuilder.OpenMainUi += main.Toggle;
    }

    public void Dispose()
    {
        Pi.UiBuilder.Draw -= windows.Draw;
        Pi.UiBuilder.OpenMainUi -= main.Toggle;
        Commands.RemoveHandler("/modmerge");
        windows.RemoveAllWindows();
    }
}

public sealed class Penumbra(IDalamudPluginInterface pi)
{
    private readonly ICallGateSubscriber<string> getDir = pi.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
    private readonly ICallGateSubscriber<Dictionary<string, string>> getList = pi.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList");
    private readonly ICallGateSubscriber<string, int> addMod = pi.GetIpcSubscriber<string, int>("Penumbra.AddMod.V5");

    public string? ModDirectory()
    {
        try { return getDir.InvokeFunc(); }
        catch { return null; }
    }

    /// <summary>Folder name → display name.</summary>
    public Dictionary<string, string> Mods()
    {
        try { return getList.InvokeFunc(); }
        catch { return []; }
    }

    /// <summary>Returns Penumbra's error code; 0 is success.</summary>
    public int AddMod(string folder) => addMod.InvokeFunc(folder);
}
