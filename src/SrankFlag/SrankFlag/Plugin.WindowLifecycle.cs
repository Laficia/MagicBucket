using System;
using System.Collections.Generic;

namespace SrankFlag;

public sealed partial class Plugin
{
    private readonly List<Action> pendingWindowCloses = [];
    private DateTime windowCloseAtUtc;
    private DateTime windowRecoveryUntilUtc;
    private uint lastWindowTerritory;
    private bool classicWindowsReady;
    private bool ClassicUi => prefs.useClassicUi || nativeHud == null || nativeHud.Unavailable;

    private void SetClassicUi(bool classic)
    {
        LoadPrefs();
        if (!classic && (nativeHud == null || nativeHud.Unavailable))
        {
            Print("原生窗口尚不可用，请检查 KamiToolKit 的加载状态。");
            return;
        }
        if (pendingWindowCloses.Count != 0)
        {
            if (IsWindowTransition() || DateTime.UtcNow < windowRecoveryUntilUtc) CancelPendingWindowClose();
            else CommitPendingWindowCloses();
        }
        if (nativeHud != null) nativeHud.BlockOpen = classic;
        if (prefs.useClassicUi == classic) return;
        prefs.useClassicUi = classic;
        if (classic) classicRevealKey = mainExpandedKey;
        classicWindowsReady = false;
        InvalidateClassicMain();
        nextAssistWindow = nextPointMapTick = 0;
        SavePrefs();
    }

    private void CancelPendingWindowClose() => pendingWindowCloses.Clear();

    private void CommitPendingWindowCloses()
    {
        foreach (var close in pendingWindowCloses) close();
        pendingWindowCloses.Clear();
    }

    private void ClientState_OnLogout(int type, int code)
    {
        EndTravelSession();
        // Window requests belong to the current login session. Zoning keeps them.
        mainWindowOpen = false;
        settingsWindowOpen = false;
        historyWindowOpen = false;
        autoRunOpen = false;
        autoHudOpen = false;
        conditionWindowOpen = false;
        conditionFloatingOpen = false;
        hiddenHuntsOpen = false;
        spawnAssistOpen = false;
        ClearHuntPointMap();
        StopAssistRelay();
        resetConfirmScope = null;
        CancelPendingWindowClose();
    }

    private bool IsWindowTransition()
        => IsZoning() || !clientState.IsLoggedIn || objectTable.LocalPlayer == null ||
           (lastWindowTerritory != 0 && lastWindowTerritory != clientState.TerritoryType);

    private void QueueNativeWindowClose(Action close)
    {
        var now = DateTime.UtcNow;
        if (ClassicUi || IsWindowTransition() || now < windowRecoveryUntilUtc) return;

        // The client can hide addons before it raises the loading flags. Defer
        // interpreting that callback until the territory has stayed stable.
        pendingWindowCloses.Add(close);
        windowCloseAtUtc = now.AddMilliseconds(500);
    }

    private bool NativeWindowsReady()
    {
        var now = DateTime.UtcNow;
        bool transitioning = IsWindowTransition();
        lastWindowTerritory = clientState.TerritoryType;
        if (transitioning)
        {
            CancelPendingWindowClose();
            windowRecoveryUntilUtc = now.AddMilliseconds(750);
            return false;
        }
        if (now < windowRecoveryUntilUtc) return false;
        if (pendingWindowCloses.Count == 0) return true;
        if (now < windowCloseAtUtc) return false;

        CommitPendingWindowCloses();
        return true;
    }
}
