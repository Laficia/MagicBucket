using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.Group;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Shell;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace SrankFlag;

public sealed partial class Plugin : IDalamudPlugin, IDisposable
{
	private sealed class UiPrefs
	{
		public bool useClassicUi { get; set; }
		public bool classicWatchPositionLocked { get; set; }
		public int windowFilterVersion { get; set; }
		public string dc { get; set; } = "";

		public Dictionary<string, DcFilter> byDc { get; set; } = new Dictionary<string, DcFilter>(StringComparer.Ordinal);
		public Dictionary<string, List<string>> watchedWorlds { get; set; } = new(StringComparer.Ordinal);
	}

	private sealed class AutoSettings
	{
		public bool autoSummonMinion { get; set; }

		public bool autoLeaveDuty { get; set; }

		public bool autoConfirmReturn { get; set; } = true;
	}

	private const string CommandName = "/srankflag";

	private const string CommandAlias = "/水桶";

	private const int Port = 18099;

	private static readonly HashSet<string> NoPointHunts = new HashSet<string>(StringComparer.Ordinal)
	{
		"俄菲翁尼厄斯", "顾尼图", "先驱勇士 阿提卡斯", "戾虫", "内尤佐缇", "得到宽恕的炫学", "山谢亚", "沉思之物", "伊休妲", "颇胝迦",
		"盐和光"
	};

	private static readonly HashSet<string> PointHunts = new HashSet<string>(StringComparer.Ordinal)
	{
		"咕尔呱洛斯", "南迪", "夺心魔", "布隆特斯", "凯撒贝希摩斯", "伽马", "兀鲁忽乃朝鲁", "多智兽", "阿格拉俄珀", "布弗鲁",
		"狭缝", "阿姆斯特朗", "厌忌之人 奇里格", "伊努索奇", "天气预报机器人"
	};

	private static readonly Dictionary<uint, uint> MinionMap = new Dictionary<uint, uint>
	{
		{ 1188u, 180u },
		{ WeeEaCensus.Territory, WeeEaCensus.CompanionId },
		{ 816u, 303u },
		{ 956u, 434u },
		{ 614u, 215u },
		{ 397u, 148u }
	};

	private readonly IGameGui gameGui;

	private readonly ICommandManager commandManager;

	private readonly IDataManager dataManager;
	private readonly ITextureProvider huntMapTextureProvider;

	private readonly IFramework framework;

	private readonly IPluginLog log;

	private readonly IChatGui chatGui;

	private readonly IClientState clientState;

	private readonly IObjectTable objectTable;

	private readonly ICondition condition;

	private readonly ITargetManager targets;

	private readonly IGameInventory gameInventory;

	private readonly IDalamudPluginInterface pi;

	private readonly IUiBuilder uiBuilder;

	private NativeHudRuntime? nativeHud;

	private readonly CancellationTokenSource cts = new CancellationTokenSource();

	private TcpListener? listener;

	private bool autoSummonMinion;

	private bool autoLeaveDuty;

	private bool autoConfirmReturn = true;

	private DateTime lastReturnClick;

	private bool returnClickLogged;

	private readonly List<uint> unlockedMinions = new List<uint>();

	private DateTime lastSummonCheck = DateTime.MinValue;

	private DateTime lastLeaveTry = DateTime.MinValue;

	private readonly string pluginDirectory;

	private bool lightMode;

	private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };
	private UiPrefs prefs = new();

	private bool prefsLoaded;

	private string AutoSettingsFile => Path.Combine(pluginDirectory, "auto_settings.json");

	private string ThemeFile => Path.Combine(pluginDirectory, "theme.txt");

	public Plugin(IDalamudPluginInterface pluginInterface, IGameGui gameGui, ICommandManager commandManager, IDataManager dataManager, IFramework framework, IPluginLog log, IChatGui chatGui, IClientState clientState, IObjectTable objectTable, ICondition condition, ITargetManager targets, IGameInventory gameInventory, IDtrBar dtrBar, ITextureProvider textureProvider)
	{
		triggerWrites = new BatchedSave(SaveTriggered);
		this.gameGui = gameGui;
		this.commandManager = commandManager;
		this.dataManager = dataManager;
		huntMapTextureProvider = textureProvider;
		this.framework = framework;
		this.log = log;
		travelSchedule = new TravelSchedule(
			(action, delay) => framework.RunOnTick(action, delay),
			EnsurePreparationLocation,
			error =>
			{
				log.Error(error, "[SrankFlag] 延时任务异常");
				AbortTravel("延时任务异常，详情见日志");
			});
		this.chatGui = chatGui;
		this.clientState = clientState;
		this.objectTable = objectTable;
		this.condition = condition;
		this.targets = targets;
		this.gameInventory = gameInventory;
		pi = pluginInterface;
		uiBuilder = pluginInterface.UiBuilder;
		try
		{
			pluginDirectory = pluginInterface.AssemblyLocation.DirectoryName ?? ".";
		}
		catch
		{
			pluginDirectory = ".";
		}
		CommandInfo info = new CommandInfo(OnCommand)
		{
			HelpMessage = "魔法水桶：/水桶 conditions 条件订阅 · /水桶 watch 订阅悬浮窗 · /水桶 size <main|auto|hud|settings|history|conditions|watch|hidden> <宽度> <高度> 调整窗口 · /水桶 打开游戏内窗口 · /水桶 history 打开 S 怪历史 · /水桶 sonar [test|probe|clear] 实时击杀自检 · /水桶 trigger 查看已被他人触发的 S（与看板一致）· /水桶 trigger main on|off 看板源开关 · /水桶 trigger scan 与看板对账 · /水桶 trigger clear 清空黑名单 · /水桶 nav <地图> <X> <Y>（开图插旗+vnav寻路） · /水桶 goto <地图> <X> <Y> [服务器] [分线] · /水桶 discard · /水桶 weea · /水桶 stop（取消全部自动流程） · /水桶 summon [手动召唤随从] · /水桶 summonauto on|off · /水桶 leaveauto on|off",
			ShowInHelp = true
		};
		this.commandManager.AddHandler(CommandName, info);
		try
		{
			this.commandManager.AddHandler(CommandAlias, info);
		}
		catch
		{
		}
		try
		{
			history = new SrankHistory(pluginDirectory, (string m) =>
			{
				this.log.Info("[魔法水桶] " + m);
			});
		}
		catch (Exception ex)
		{
			history = null;
			try
			{
				this.log.Warning("[魔法水桶] 历史库初始化失败，历史功能停用：" + ex.Message);
			}
			catch
			{
			}
		}
		LoadAutoSettings();
		RefreshUnlockedMinions();
		LoadSrankData();
		InitSpawnAssist();
		InitSpawnAssistAlerts(dtrBar);
		this.framework.Update += Framework_OnUpdate;
		this.clientState.Login += ClientState_OnLogin;
		this.clientState.Logout += ClientState_OnLogout;
		uiBuilder.Draw += DrawMainWindow;
		try
		{
			this.chatGui.ChatMessage += OnChatMessage;
		}
		catch
		{
		}
		try
		{
			this.chatGui.ChatMessage += OnSonarKillChatMessage;
		}
		catch
		{
		}
		StartServer();
		InitNativeHud();
	}

	public void Dispose()
	{
		EndTravelSession();
		try
		{
			SavePrefs();
		}
		catch
		{
		}
		commandManager.RemoveHandler(CommandName);
		commandManager.RemoveHandler(CommandAlias);
		framework.Update -= Framework_OnUpdate;
		pi.ActivePluginsChanged -= OnAssistPluginsChanged;
		counterService?.Dispose();
		StopAssistRelay();
		assistRelay.Dispose();
		DisposeSpawnAssistAlerts();
		clientState.Login -= ClientState_OnLogin;
		clientState.Logout -= ClientState_OnLogout;
		uiBuilder.Draw -= DrawMainWindow;
		try
		{
			nativeHud?.Shutdown();
		}
		catch
		{
		}
		try
		{
			chatGui.ChatMessage -= OnChatMessage;
		}
		catch
		{
		}
		try
		{
			chatGui.ChatMessage -= OnSonarKillChatMessage;
		}
		catch
		{
		}
		cts.Cancel();
		if(bearBulk.IsValueCreated)bearBulk.Value.Dispose();
		bearRequest?.Cancel();
		bearRequest?.Dispose();
		try
		{
			listener?.Stop();
		}
		catch
		{
		}
		listener = null;
		cts.Dispose();
	}

	private void OnCommand(string command, string args)
	{
		string[] array = (args ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
		if (array.Length == 0)
		{
			mainWindowOpen = !mainWindowOpen;
			ApplyMainWindowNow();
			Print(mainWindowOpen ? "主窗已打开" : "主窗已关闭（再敲 /水桶 可开回来）");
			return;
		}
		switch (array[0].ToLowerInvariant())
		{
		case "助手":
		case "assist":
			ToggleSpawnAssist();
			break;
		case "联机":
			CancelPendingWindowClose();
			spawnAssistOpen = true;
			assistTab = 4;
			nextAssistWindow = 0;
			break;
		case "点位":
			CancelPendingWindowClose();
			spawnAssistOpen = true;
			assistTab = 1;
			nextAssistWindow = 0;
			break;
		case "dc":
			if(array.Length==2&&srankData?.dcs.Any(dc=>dc.dc==array[1])==true)SelectDc(array[1]);
			else Print("用法：/水桶 dc <豆豆柴|莫古力|猫小胖|陆行鸟>");
			break;
		case "refresh":
			MaybeStartBearFetch(force:true,notify:true);
			break;
		case "雀巢":
		case "nest":
			if (huntPointMapOpen) RequestShownHuntMapPoints(nestOnly: true);
			else MaybeStartBearFetch(force: true, notify: true, nestOnly: true);
			break;
		case "settings":
			settingsWindowOpen = !settingsWindowOpen;
			nativeHud?.SetSettingsWindowOpen(settingsWindowOpen);
			break;
		case "detail":
			string query = string.Join(" ", array.Skip(1));
			var detailRow = BuildMainSnapshot().Hunts.FirstOrDefault(row => query.Length == 0 || row.Cn.Contains(query, StringComparison.OrdinalIgnoreCase) || row.En.Contains(query, StringComparison.OrdinalIgnoreCase));
			if (detailRow == null) { Print("当前筛选中没有匹配的 S 怪。"); break; }
			mainWindowOpen = true;
			FocusMainDetail(detailRow.Key);
			ApplyMainWindowNow();
			break;
		case "size":
			if (array.Length == 4 && int.TryParse(array[2], out int width) && int.TryParse(array[3], out int height) && width > 0 && height > 0 && ResizeBucketWindow(array[1], width, height))
				Print($"窗口尺寸已保存：{array[1]} · {width}×{height}");
			else
				Print("用法：/水桶 size <main|map|assist|auto|hud|settings|history|conditions|watch|hidden> <宽度> <高度>；也可拖动右下角调整。");
			break;
		case "history":
			historyWindowOpen = !historyWindowOpen;
			ApplyHistoryWindowNow();
			Print(historyWindowOpen ? "S 怪历史窗口已打开" : "S 怪历史窗口已关闭");
			break;
		case "watch":
			ToggleConditionFloating();
			break;
		case "conditions":
		case "condition":
			ToggleConditions();
			break;
		case "sonar":
			SonarCommand((array.Length > 1) ? array[1].ToLowerInvariant() : "");
			break;
		case "trigger":
			TriggerCommand(array);
			break;
		case "auto":
			autoRunOpen = !autoRunOpen;
			nativeHud?.SetAutoWindowOpen(autoRunOpen);
			Print(autoRunOpen ? "自动前往悬浮窗已打开（勾选服务器和 S 后点开始）" : "自动前往悬浮窗已关闭");
			break;
		case "hud":
			autoHudOpen = !autoHudOpen;
			nativeHud?.SetHudWindowOpen(autoHudOpen);
			Print(autoHudOpen ? "触发悬浮窗已打开" : "触发悬浮窗已关闭（主窗按钮或 /水桶 hud 可再打开）");
			break;
		case "flag":
		{
			float result6;
			float result7;
			if (array.Length < 4)
			{
				Print("flag 需要：地图 X Y");
			}
			else if (!float.TryParse(array[^2], NumberStyles.Float, CultureInfo.InvariantCulture, out result6) || !float.TryParse(array[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out result7))
			{
				Print("坐标要写成数字");
			}
			else
			{
				Print(Flag(string.Join(' ', array[1..^2]), result6, result7).Message);
			}
			break;
		}
		case "goto":
		{
			int num = -1;
			int num2 = -1;
			for (int num3 = array.Length - 1; num3 >= 1; num3--)
			{
				if (float.TryParse(array[num3], NumberStyles.Float, CultureInfo.InvariantCulture, out var _))
				{
					if (num >= 0)
					{
						num2 = num3;
						break;
					}
					num = num3;
				}
			}
			if (num2 < 0 || num < 0)
			{
				Print("goto 需要：地图 X Y [服务器] [分线]");
				break;
			}
			float x = float.Parse(array[num2], NumberStyles.Float, CultureInfo.InvariantCulture);
			float y = float.Parse(array[num], NumberStyles.Float, CultureInfo.InvariantCulture);
			string map = string.Join(' ', array[1..num2]);
			string[] array2 = array.Skip(num + 1).ToArray();
			string world = ((array2.Length != 0) ? array2[0] : "");
			int line = ((array2.Length > 1 && int.TryParse(array2[1], out var result9)) ? result9 : 0);
			Print(Goto(map, x, y, world, line).Message);
			break;
		}
		case "telepo":
		{
			float result;
			float result2;
			if (array.Length < 4)
			{
				Print("telepo 需要：地图 X Y");
			}
			else if (!float.TryParse(array[^2], NumberStyles.Float, CultureInfo.InvariantCulture, out result) || !float.TryParse(array[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out result2))
			{
				Print("坐标要写成数字");
			}
			else
			{
				Print(TeleportNearest(string.Join(' ', array[1..^2]), result, result2).Message);
			}
			break;
		}
		case "worldtravel":
			if (array.Length < 2)
			{
				Print("worldtravel 需要：服务器名");
			}
			else
			{
				Print(WorldTravel(string.Join(' ', array[1..])).Message);
			}
			break;
		case "insc":
		{
			if (array.Length < 2 || !int.TryParse(array[1], out var result3))
			{
				Print("insc 需要：分线编号");
			}
			else
			{
				Print(ChangeInstance(result3).Message);
			}
			break;
		}
		case "discard":
			Print(DiscardTrigger().Message);
			break;
		case "weea":
			PrintWeeEa();
			break;
		case "nav":
		{
			float result4;
			float result5;
			if (array.Length < 4)
			{
				Print("nav 需要：地图 X Y");
			}
			else if (!float.TryParse(array[^2], NumberStyles.Float, CultureInfo.InvariantCulture, out result4) || !float.TryParse(array[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out result5))
			{
				Print("坐标要写成数字");
			}
			else
			{
				Print(NavTo(string.Join(' ', array[1..^2]), result4, result5).Message);
			}
			break;
		}
		case "summon":
			Print(SummonForCurrentTerritory());
			break;
		case "summonauto":
			if (array.Length >= 2)
			{
				autoSummonMinion = ParseOn(array[1]);
			}
			if (autoSummonMinion)
			{
				RefreshUnlockedMinions();
			}
			SaveAutoSettings();
			Print("自动召唤随从：" + (autoSummonMinion ? "已开启" : "已关闭"));
			break;
		case "leaveauto":
			if (array.Length >= 2)
			{
				autoLeaveDuty = ParseOn(array[1]);
			}
			SaveAutoSettings();
			Print("独身自动退本：" + (autoLeaveDuty ? "已开启" : "已关闭"));
			break;
		case "return":
		case "倒地":
			if (array.Length >= 2)
			{
				autoConfirmReturn = ParseOn(array[1]);
			}
			SaveAutoSettings();
			Print("倒地自动点「确定」返回：" + (autoConfirmReturn ? "已开启" : "已关闭") + (autoConfirmReturn ? "（副本里想躺平等复活就先关掉）" : ""));
			break;
		case "解窗口锁":
		case "lock":
		case "unlock":
		case "解锁":
		case "锁窗":
			Print("v1.2.9 起已移除窗口强锁：/水桶 直接开关主窗，过图落地后会自动恢复。");
			break;
		case "stop":
		case "halt":
		case "cancel":
		case "停止":
			StopAll();
			break;
		case "ui":
			mainWindowOpen = !mainWindowOpen;
			ApplyMainWindowNow();
			break;
		case "legacy":
		case "原版":
		case "native":
		case "原生":
			SetClassicUi(array[0].Equals("legacy", StringComparison.OrdinalIgnoreCase) || array[0] == "原版");
			mainWindowOpen = true;
			ApplyMainWindowNow();
			break;
		case "mount":
			Resume();
			MountUpThen(() =>
			{
				Print("[坐骑] 流程结束");
			});
			break;
		default:
			Print("未知子命令。");
			break;
		}
	}

	private void ClientState_OnLogin()
	{
		Resume();
		RefreshUnlockedMinions();
	}

	private unsafe void RefreshUnlockedMinions()
	{
		try
		{
			if (!clientState.IsLoggedIn)
			{
				return;
			}
			unlockedMinions.Clear();
			foreach (KeyValuePair<uint, uint> item in MinionMap)
			{
				if (UIState.Instance()->IsCompanionUnlocked(item.Value))
				{
					unlockedMinions.Add(item.Value);
				}
			}
		}
		catch
		{
		}
	}

	private long nextUpdateWarning;

	private void Framework_OnUpdate(IFramework framework)
	{
		try
		{
			if (autoSummonMinion) TryAutoSummon();
			if (autoLeaveDuty) TryAutoLeave();
			TryAutoConfirmReturn();
			TickTriggeredGuard();
		}
		catch (Exception ex) { LogUpdateError("自动任务", ex); }

		try
		{
			TickRefresh();
			TickSpawnServices();
		}
		catch (Exception ex) { LogUpdateError("数据同步", ex); }

		// A failure in an optional integration must not freeze native window input.
		try { TickNativeHud(); }
		catch (Exception ex) { LogUpdateError("窗口刷新", ex); }
	}

	private void LogUpdateError(string operation, Exception exception)
	{
		long now = Environment.TickCount64;
		if (now < nextUpdateWarning) return;
		nextUpdateWarning = now + 10000;
		log.Warning(exception, $"[魔法水桶] {operation}异常，已跳过本帧");
	}

	private void LoadAutoSettings()
	{
		try
		{
			if (File.Exists(AutoSettingsFile))
			{
				var autoSettings = JsonSerializer.Deserialize<AutoSettings>(File.ReadAllText(AutoSettingsFile));
				if (autoSettings != null)
				{
					autoSummonMinion = autoSettings.autoSummonMinion;
					autoLeaveDuty = autoSettings.autoLeaveDuty;
					autoConfirmReturn = autoSettings.autoConfirmReturn;
				}
			}
		}
		catch
		{
		}
	}

	private void SaveAutoSettings()
	{
		try
		{
			AutoSettings value = new AutoSettings
			{
				autoSummonMinion = autoSummonMinion,
				autoLeaveDuty = autoLeaveDuty,
				autoConfirmReturn = autoConfirmReturn
			};
			File.WriteAllText(AutoSettingsFile, JsonSerializer.Serialize(value));
		}
		catch
		{
		}
	}

	private unsafe void TryAutoConfirmReturn()
	{
		if (!autoConfirmReturn || (!autoRunning && !autoPaused))
		{
			return;
		}
		try
		{
			if (!Dead())
			{
				returnClickLogged = false;
				lastReturnClick = default;
				return;
			}
		}
		catch
		{
			return;
		}
		if (DateTime.Now - lastReturnClick <= TimeSpan.FromMilliseconds(500L))
		{
			return;
		}
		try
		{
			AddonSelectYesno* addonByName = gameGui.GetAddonByName<AddonSelectYesno>("SelectYesno");
			if (addonByName != null && addonByName->IsVisible)
			{
				lastReturnClick = DateTime.Now;
				addonByName->FireCallbackInt(0);
				if (!returnClickLogged)
				{
					returnClickLogged = true;
					Print("[自动前往] 已自动点「确定」，传送到返回点");
				}
			}
		}
		catch
		{
		}
	}

	private unsafe void TryAutoSummon()
	{
		if (DateTime.Now - lastSummonCheck <= TimeSpan.FromSeconds(2L))
		{
			return;
		}
		lastSummonCheck = DateTime.Now;
		uint territoryType = clientState.TerritoryType;
		if (!MinionMap.TryGetValue(territoryType, out var value) || !unlockedMinions.Contains(value) || condition[ConditionFlag.Mounted] || condition[ConditionFlag.RidingPillion] || condition[ConditionFlag.MountOrOrnamentTransition] || condition[ConditionFlag.Mounting] || condition[ConditionFlag.Mounting71])
		{
			return;
		}
		ActionManager* ptr = ActionManager.Instance();
		if (ptr == null || ptr->GetActionStatus(ActionType.Companion, value, 3758096384uL, checkRecastActive: true, checkCastingActive: true, null) != 0)
		{
			return;
		}
		if (objectTable.LocalPlayer is not { } owner) return;
		foreach (IGameObject item in objectTable)
		{
			if (item is ICharacter { ObjectKind: Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Companion } character && character.OwnerId == owner.EntityId)
			{
				if (character.BaseId == value)
				{
					return;
				}
				break;
			}
		}
		ptr->UseAction(ActionType.Companion, value, 3758096384uL, 0u, ActionManager.UseActionMode.None, 0u, null);
	}

	private unsafe string SummonForCurrentTerritory()
	{
		uint territoryType = clientState.TerritoryType;
		if (!MinionMap.TryGetValue(territoryType, out var value))
		{
			return $"当前地图（territory {territoryType}）没有配置自动召唤随从。";
		}
		if (!unlockedMinions.Contains(value))
		{
			return $"随从 {value} 还没解锁，无法召唤。";
		}
		ActionManager* ptr = ActionManager.Instance();
		if (ptr == null)
		{
			return "动作系统未就绪";
		}
		if (ptr->GetActionStatus(ActionType.Companion, value, 3758096384uL, checkRecastActive: true, checkCastingActive: true, null) == 0)
		{
			ptr->UseAction(ActionType.Companion, value, 3758096384uL, 0u, ActionManager.UseActionMode.None, 0u, null);
			return $"已召唤随从（minionId {value}）。";
		}
		return $"随从 {value} 当前不可用（冷却/条件不满足）。";
	}

	private unsafe void TryAutoLeave()
	{
		uint territory = clientState.TerritoryType;
		if (territory != AutoLeaveRule.Territory || DateTime.UtcNow - lastLeaveTry < TimeSpan.FromSeconds(1)) return;
		lastLeaveTry = DateTime.UtcNow;
		var finder = ContentsFinder.Instance();
		var group = GroupManager.Instance();
		var game = GameMain.Instance();
		if (game == null || group == null || finder == null ||
		    !AutoLeaveRule.Allows(territory, game->CurrentContentFinderConditionId, CurrentJobId(), group->MainGroup.MemberCount,
		        finder->QueueInfo.PoppedContentIsUnrestrictedParty, condition[ConditionFlag.BoundByDuty], IsZoning())) return;
		if (!EventFramework.CanLeaveCurrentContent()) return;
		EventFramework.LeaveCurrentContent(forced: true);
		Print("青魔自动退本：已请求退出单人解限的火神讨伐战。");
	}

	private void SetLightTheme(bool light)
	{
		lightMode = light;
		try
		{
			File.WriteAllText(ThemeFile, light ? "light" : "dark");
		}
		catch
		{
		}
	}

	private string LoadDcPref()
	{
		LoadPrefs();
		if (prefs.dc.Length > 0)
		{
			return prefs.dc;
		}
		try
		{
			string path = Path.Combine(pluginDirectory, "dc.txt");
			return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
		}
		catch
		{
			return "";
		}
	}

	private void LoadPrefs()
	{
		if (prefsLoaded)
		{
			return;
		}
		prefsLoaded = true;
		try
		{
			string path = Path.Combine(pi.GetPluginConfigDirectory(), "prefs.json");
			if (!File.Exists(path)) path = Path.Combine(pluginDirectory, "prefs.json");
			if (File.Exists(path))
			{
				prefs = JsonSerializer.Deserialize<UiPrefs>(File.ReadAllText(path)) ?? prefs;
				prefs.byDc ??= new(StringComparer.Ordinal);
				prefs.dc ??= "";
			}
			else prefs.useClassicUi = true;
		}
		catch (Exception ex)
		{
			log.Warning("[SrankFlag] prefs.json 读取失败：" + ex.Message);
		}
		if (prefs.windowFilterVersion < 1)
		{
			foreach (DcFilter filter in prefs.byDc.Values) if (filter != null) filter.onlyOpen = true;
			prefs.windowFilterVersion = 1;
		}
	}

	private void SavePrefs()
	{
		try
		{
			CaptureFilter();
			filterSaveDue = 0;
			string path = Path.Combine(pi.GetPluginConfigDirectory(), "prefs.json");
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(prefs, PrettyJson));
			File.Move(path + ".tmp", path, true);
		}
		catch (Exception ex)
		{
			log.Warning("[SrankFlag] prefs.json 写入失败：" + ex.Message);
		}
		try
		{
			nativeHud?.ForceMainRefresh();
		}
		catch
		{
		}
	}

	private void CaptureFilter()
	{
		if (currentDc.Length == 0) return;
		prefs.dc = currentDc;
		prefs.byDc[currentDc] = mainFilters.Capture();
	}

	private void ApplyFilter(string dc, SnapshotData data)
	{
		LoadPrefs();
		mainFilters.Load(prefs.byDc.GetValueOrDefault(dc), data.worlds);
		filterSaveDue = 0;
		InvalidateClassicMain();
	}

	private string TerritoryName(uint terr)
	{
		try
		{
			TerritoryType? territoryType = dataManager.GetExcelSheet<TerritoryType>()?.GetRow(terr);
			string result;
			if (territoryType.HasValue)
			{
				TerritoryType valueOrDefault = territoryType.GetValueOrDefault();
				if (valueOrDefault.PlaceName.RowId != 0)
				{
					result = valueOrDefault.PlaceName.Value.Name.ToString();
					goto IL_0084;
				}
			}
			result = terr.ToString();
			goto IL_0084;
			IL_0084:
			return result;
		}
		catch
		{
			return terr.ToString();
		}
	}

	private static bool ParseOn(string? s) =>
		s?.Trim().ToLowerInvariant() is "on" or "1" or "true" or "yes" or "开" or "开启";

	private string CurrentWorldName()
	{
		try
		{
			return objectTable.LocalPlayer?.CurrentWorld.Value.Name.ToString() ?? "";
		}
		catch
		{
			return "";
		}
	}

	private unsafe uint GetCurrentInstance()
	{
		try
		{
			return UIState.Instance()->PublicInstance.InstanceId;
		}
		catch
		{
			return 0u;
		}
	}

	private void Say(string text, bool force = false)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		int generation = runGen;
		try
		{
			framework.RunOnFrameworkThread(() =>
			{
				try
				{
					if (generation != runGen || (!force && (halted || !EnsurePreparationLocation())))
					{
						log.Debug("[SrankFlag] 已停止，丢弃命令：" + text);
					}
					else if (!commandManager.ProcessCommand(text))
					{
						ExecuteGameCommand(text);
					}
				}
				catch (Exception exception2)
				{
					log.Error(exception2, "[SrankFlag] 命令执行异常：" + text);
				}
			});
		}
		catch (Exception exception)
		{
			log.Error(exception, "[SrankFlag] Say failed");
		}
	}

	private unsafe void ExecuteGameCommand(string command)
	{
		try
		{
			RaptureShellModule* ptr = RaptureShellModule.Instance();
			if (ptr == null)
			{
				log.Warning("[SrankFlag] RaptureShellModule 不可用，命令没发出去：" + command);
				return;
			}
			UIModule* uiModule = UIModule.Instance();
			Utf8String* ptr2 = Utf8String.FromString(command);
			if (ptr2 == null)
			{
				log.Warning("[SrankFlag] 构造命令字符串失败：" + command);
				return;
			}
			try
			{
				ptr->ExecuteCommandInner(ptr2, uiModule);
			}
			finally
			{
				ptr2->Dtor();
			}
			log.Debug("[SrankFlag] 游戏命令已执行：" + command);
		}
		catch (Exception exception)
		{
			log.Error(exception, "[SrankFlag] 执行游戏命令失败：" + command);
		}
	}

	private List<string> SearchZones(string keyword, int limit)
	{
		List<string> list = new List<string>();
		string value = Normalize(keyword);
		ExcelSheet<Lumina.Excel.Sheets.Map> excelSheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>();
		if (excelSheet == null)
		{
			return list;
		}
		foreach (Lumina.Excel.Sheets.Map item in excelSheet)
		{
			string text = SafeMapName(item);
			if (text.Length != 0 && Normalize(text).Contains(value, StringComparison.Ordinal))
			{
				if (!list.Contains(text))
				{
					list.Add(text);
				}
				if (list.Count >= limit)
				{
					return list;
				}
			}
		}
		return list;
	}

	private static string SafeMapName(Lumina.Excel.Sheets.Map row)
	{
		try
		{
			return (row.PlaceName.RowId == 0) ? string.Empty : row.PlaceName.Value.Name.ToString();
		}
		catch
		{
			return string.Empty;
		}
	}

	private static string SafePlaceName(TerritoryType row)
	{
		try
		{
			return (row.PlaceName.RowId == 0) ? string.Empty : row.PlaceName.Value.Name.ToString();
		}
		catch
		{
			return string.Empty;
		}
	}

	private static string SafePlaceNameFrom(Lumina.Excel.Sheets.Aetheryte row)
	{
		try
		{
			return (row.PlaceName.RowId == 0) ? string.Empty : row.PlaceName.Value.Name.ToString();
		}
		catch
		{
			return string.Empty;
		}
	}

	private static string Normalize(string s)
	{
		return (s ?? string.Empty).Replace(" ", string.Empty).Replace("\u3000", string.Empty).Trim();
	}

	private void Print(string msg)
	{
		try
		{
			framework.RunOnFrameworkThread(() =>
			{
				try
				{
					chatGui.Print("[魔法水桶] " + msg);
				}
				catch
				{
				}
			});
		}
		catch
		{
			log.Information("[SrankFlag] " + msg);
		}
	}

}
