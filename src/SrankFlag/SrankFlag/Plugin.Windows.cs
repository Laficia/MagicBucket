using System;

namespace SrankFlag;

public sealed partial class Plugin
{
	private SrankHistory? history;

	private bool historyWindowOpen;

	private HistoryFilter historyFilter;

	private int historyPage;

	private string mainExpandedKey = "";

	private bool mainWindowOpen;

	private bool settingsWindowOpen;

	private void ApplyMainWindowNow()
	{
		CancelPendingWindowClose();
		try
		{
			nativeHud?.ReviveAfterError();
			nativeHud?.SetMainWindowOpen(mainWindowOpen);
		}
		catch (Exception exception)
		{
			try
			{
				log.Warning(exception, "[魔法水桶] 主窗状态同步失败");
			}
			catch
			{
			}
		}
	}

	private void ApplyHistoryWindowNow()
	{
		try
		{
			nativeHud?.ReviveAfterError();
			nativeHud?.SetHistoryWindowOpen(historyWindowOpen);
			nativeHud?.ForceHistoryRefresh();
		}
		catch (Exception exception)
		{
			try
			{
				log.Warning(exception, "[魔法水桶] 历史窗口状态同步失败");
			}
			catch
			{
			}
		}
	}

	private void InitNativeHud()
	{
		try
		{
			nativeHud = new NativeHudRuntime(BuildHudActions(), BuildAutoWindowActions(), BuildMainActions(), BuildSettingsActions(), BuildHistoryActions(), BuildConditionActions(), BuildConditionFloatingActions(), BuildHiddenHuntActions(), (string msg) =>
			{
				log.Info("[魔法水桶] " + msg);
			});
			nativeHud.BeginInit(pi);
		}
		catch (Exception exception)
		{
			nativeHud = null;
			try
			{
				log.Error(exception, "[魔法水桶] 原生窗口初始化失败，回退 ImGui");
			}
			catch
			{
			}
		}
	}

	private Func<HudSnapshot>? buildHudSnapshot;
	private Func<AutoWindowSnapshot>? buildAutoSnapshot;
	private Func<MainSnapshot>? buildMainSnapshot;
	private Func<SettingsSnapshot>? buildSettingsSnapshot;
	private Func<HistorySnapshot>? buildHistorySnapshot;

	private void TickNativeHud()
	{
		classicWindowsReady = NativeWindowsReady();
		if (!classicWindowsReady) return;
		if (nativeHud?.ApplyPresentationMode(ClassicUi) == false)
		{
			classicWindowsReady = false;
			return;
		}
		if (ClassicUi)
		{
			TickHuntPointMapWindow();
			return;
		}
		TickConditionUi();
		TickHiddenHuntUi();
		TickSpawnAssistWindow();
		TickHuntPointMapWindow();
		var nativeHudRuntime = nativeHud;
		if (nativeHudRuntime == null)
		{
			return;
		}
		try
		{
			nativeHudRuntime.Tick(autoHudOpen, buildHudSnapshot ??= BuildHudSnapshot);
		}
		catch (Exception exception)
		{
			nativeHud = null;
			try
			{
				log.Error(exception, "[魔法水桶] 原生 HUD 同步异常，回退 ImGui 悬浮窗");
				return;
			}
			catch
			{
				return;
			}
		}
		try
		{
			nativeHudRuntime.TickAuto(autoRunOpen, buildAutoSnapshot ??= BuildAutoWindowSnapshot);
		}
		catch (Exception exception2)
		{
			try
			{
				log.Error(exception2, "[魔法水桶] 自动前往原生窗口同步异常，本帧跳过");
			}
			catch
			{
			}
		}
		try
		{
			bool wantOpen = mainWindowOpen;
			nativeHudRuntime.TickMain(wantOpen, buildMainSnapshot ??= BuildMainSnapshot);
		}
		catch (Exception exception3)
		{
			try
			{
				log.Error(exception3, "[魔法水桶] 主窗口原生同步异常，本帧跳过");
			}
			catch
			{
			}
		}
		try
		{
			nativeHudRuntime.TickSettings(settingsWindowOpen, buildSettingsSnapshot ??= BuildSettingsSnapshot);
		}
		catch (Exception exception4)
		{
			try
			{
				log.Error(exception4, "[魔法水桶] 设置面板原生同步异常，本帧跳过");
			}
			catch
			{
			}
		}
		try
		{
			nativeHudRuntime.TickHistory(historyWindowOpen, buildHistorySnapshot ??= BuildHistorySnapshot);
		}
		catch (Exception exception5)
		{
			try
			{
				log.Error(exception5, "[魔法水桶] 历史窗口原生同步异常，本帧跳过");
			}
			catch
			{
			}
		}
	}

	private SettingsActions BuildSettingsActions()
	{
		return new SettingsActions
		{
			Toggle = (string key) =>
			{
				switch (key)
				{
				case "main":
					mainWindowOpen = !mainWindowOpen;
					ApplyMainWindowNow();
					break;
				case "auto":
					autoRunOpen = !autoRunOpen;
					nativeHud?.SetAutoWindowOpen(autoRunOpen);
					break;
				case "hud":
					autoHudOpen = !autoHudOpen;
					nativeHud?.SetHudWindowOpen(autoHudOpen);
					break;
				case "conditions":
					ToggleConditions();
					break;
				case "summon":
					autoSummonMinion = !autoSummonMinion;
					if (autoSummonMinion)
					{
						RefreshUnlockedMinions();
					}
					SaveAutoSettings();
					break;
				case "leave":
					autoLeaveDuty = !autoLeaveDuty;
					SaveAutoSettings();
					break;
				case "return":
					autoConfirmReturn = !autoConfirmReturn;
					SaveAutoSettings();
					break;
				case "theme":
					SetLightTheme(!lightMode);
					break;
				}
				nativeHud?.ForceSettingsRefresh();
				nativeHud?.ForceMainRefresh();
			},
			Refresh = RefreshFromWindow,
			Closed = () => QueueNativeWindowClose(() => settingsWindowOpen = false)
		};
	}

	private SettingsSnapshot BuildSettingsSnapshot()
	{
		return new SettingsSnapshot
		{
			ShowMain = mainWindowOpen,
			ShowAuto = autoRunOpen,
			ShowHud = autoHudOpen,
			ShowConditions = conditionWindowOpen,
			AutoSummon = autoSummonMinion,
			AutoLeave = autoLeaveDuty,
			ConfirmReturn = autoConfirmReturn,
			LightTheme = lightMode,
			Status = ((restartAt > 0.0) ? ("维护 T 已同步 · " + BoardLabel) : ("当前大区 · " + BoardLabel))
		};
	}

	private HistoryActions BuildHistoryActions()
	{
		return new HistoryActions
		{
			SetFilter = (HistoryFilter f) =>
			{
				historyFilter = f;
				historyPage = 0;
				nativeHud?.ForceHistoryRefresh();
			},
			PageBy = (int delta) =>
			{
				historyPage = Math.Max(0, historyPage + delta);
				nativeHud?.ForceHistoryRefresh();
			},
			Clear = () =>
			{
				history?.Clear();
				historyPage = 0;
				nativeHud?.ForceHistoryRefresh();
				Print("已清空 S 怪历史记录（srank_history.json）");
			},
			Closed = () => QueueNativeWindowClose(() => historyWindowOpen = false)
		};
	}

	private HistorySnapshot BuildHistorySnapshot()
	{
		var srankHistory = history;
		HistorySnapshot historySnapshot = ((srankHistory != null) ? srankHistory.Snapshot(historyFilter, historyPage) : new HistorySnapshot
		{
			Status = "历史库未就绪"
		});
		if (historySnapshot.Page != historyPage)
		{
			historyPage = historySnapshot.Page;
		}
		return historySnapshot;
	}

	private void DrawMainWindow()
	{
		if (filterSaveDue != 0 && Environment.TickCount64 >= filterSaveDue) SavePrefs();
		if (!ClassicUi || !classicWindowsReady || !clientState.IsLoggedIn) return;
		DrawClassicMain();
		if (ClassicUi) DrawClassicAuxiliary();
		if (ClassicUi) DrawClassicSubscriptions();
		if (ClassicUi) DrawClassicHuntPointMap();
	}
}
