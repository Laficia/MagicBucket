namespace SrankFlag;

// Compile the plugin's actual switch/close/zone handlers against small substitutes for game services.
public sealed partial class Plugin
{
    private sealed class Preferences { internal bool useClassicUi; }
    private sealed class NativeWindows { internal bool BlockOpen, Unavailable; }
    private sealed class Client { internal bool IsLoggedIn = true; internal uint TerritoryType = 141; }
    private sealed class ObjectTable { internal object? LocalPlayer = new(); }
    private readonly Preferences prefs = new();
    private readonly Client clientState = new();
    private readonly ObjectTable objectTable = new();
    private readonly NativeWindows? nativeHud = new();
    private bool zoning, mainWindowOpen, settingsWindowOpen, historyWindowOpen, autoRunOpen, autoHudOpen;
    private bool conditionWindowOpen, conditionFloatingOpen, hiddenHuntsOpen, spawnAssistOpen, mapOpen;
    private string mainExpandedKey = "", classicRevealKey = "";
    private object? resetConfirmScope;
    private long nextAssistWindow, nextPointMapTick;
    private int saves;
    private string? message;
    private bool IsZoning() => zoning;
    private void ClearHuntPointMap() => mapOpen = false;
    private void LoadPrefs() { }
    private void SavePrefs() => saves++;
    private void Print(string value) => message = value;
    private void InvalidateClassicMain() { }
    private bool travelSessionEnded;
    private void EndTravelSession() => travelSessionEnded = true;
    private void StopAssistRelay() { }

    internal static void CheckPresentation(Action<bool, string> check)
    {
        var ui = new Plugin { mainExpandedKey = "红玉海|Safat", mainWindowOpen = true,
            conditionWindowOpen = true, hiddenHuntsOpen = true, mapOpen = true, classicWindowsReady = true,
            nextPointMapTick = 1000, nextAssistWindow = 2000 };
        ui.QueueNativeWindowClose(() => ui.hiddenHuntsOpen = false);
        check(!ui.NativeWindowsReady() && ui.hiddenHuntsOpen, "native X must allow time for the client to announce zoning");
        ui.SetClassicUi(true);
        check(!ui.hiddenHuntsOpen && ui.mainWindowOpen && ui.conditionWindowOpen && ui.mapOpen,
            "a user-closed window reopened when another open window switched renderer");
        check(ui.ClassicUi && ui.nativeHud!.BlockOpen && !ui.classicWindowsReady,
            "the old presenter or a queued native open could overlap the new presenter");
        check(ui.classicRevealKey == ui.mainExpandedKey && ui.saves == 1, "expanded detail or the newly chosen mode was lost");
        check(ui.nextAssistWindow == 0 && ui.nextPointMapTick == 0, "the newly selected presenter was waiting for a stale refresh deadline");
        ui.SetClassicUi(true);
        check(ui.saves == 1 && ui.pendingWindowCloses.Count == 0, "selecting the active mode changed persistent state");

        ui.QueueNativeWindowClose(() => ui.mapOpen = false);
        check(ui.pendingWindowCloses.Count == 0, "switch-generated native hide entered the user-close queue");
        ui.SetClassicUi(false);
        check(!ui.ClassicUi && !ui.nativeHud!.BlockOpen && ui.mapOpen && ui.mainExpandedKey == "红玉海|Safat",
            "returning to native discarded an open map, expanded detail, or native opens");
        ui.QueueNativeWindowClose(() => ui.conditionWindowOpen = false);
        ui.clientState.TerritoryType++;
        ui.SetClassicUi(true);
        check(ui.conditionWindowOpen && ui.pendingWindowCloses.Count == 0,
            "a hide on the frame of a territory change was mistaken for a user close");
        check(!ui.NativeWindowsReady(), "the UI rendered during a territory change");
        ui.zoning = true;
        check(!ui.NativeWindowsReady(), "the UI rendered during a load screen");
        ui.zoning = false;
        check(!ui.NativeWindowsReady(), "the UI skipped its recovery period after zoning");
        ui.windowRecoveryUntilUtc = DateTime.UtcNow.AddSeconds(-1);
        check(ui.NativeWindowsReady() && ui.mapOpen, "an open map failed to survive zone recovery");

        ui.SetClassicUi(false);
        ui.QueueNativeWindowClose(() => ui.mapOpen = false);
        ui.windowCloseAtUtc = DateTime.UtcNow.AddSeconds(-1);
        check(ui.NativeWindowsReady() && !ui.mapOpen && ui.pendingWindowCloses.Count == 0, "a stable native X was lost");
        ui.nativeHud!.Unavailable = true;
        ui.SetClassicUi(false);
        check(ui.ClassicUi && ui.message != null, "an unavailable native presenter left the user without a UI");
        ui.settingsWindowOpen = ui.historyWindowOpen = ui.autoRunOpen = ui.autoHudOpen = true;
        ui.conditionFloatingOpen = ui.hiddenHuntsOpen = ui.spawnAssistOpen = ui.mapOpen = true;
        ui.resetConfirmScope = new();
        check(!ui.travelSessionEnded, "A map or UI transition cancelled the travel session");
        ui.ClientState_OnLogout(0, 0);
        check(ui.travelSessionEnded, "Pending travel actions survived logout");
        check(!ui.mainWindowOpen && !ui.settingsWindowOpen && !ui.historyWindowOpen && !ui.autoRunOpen && !ui.autoHudOpen &&
            !ui.conditionWindowOpen && !ui.conditionFloatingOpen && !ui.hiddenHuntsOpen && !ui.spawnAssistOpen && !ui.mapOpen &&
            ui.resetConfirmScope == null, "an old session requested windows or reset confirmation after logout");
        ui.clientState.IsLoggedIn = false;
        check(!ui.NativeWindowsReady(), "logged-out windows became ready for display");
    }
}
