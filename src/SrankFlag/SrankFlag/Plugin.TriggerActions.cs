using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Statuses;
using Dalamud.Game.Inventory;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Game.NativeWrapper;
using Dalamud.Plugin.Ipc;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace SrankFlag;

public sealed partial class Plugin
{
	private enum PrepKind
	{
		Pet,
		Cook,
		Blu,
		Garden,
		Warrior
	}

	private readonly record struct HuntPrep(PrepKind Kind, string Arg);

	private readonly record struct DiscardResult(bool Ok, string Message);

	private readonly record struct WeeEaResult(bool Ok, string Message, List<string> Names, int? WeeEaCount = null, int? OtherCount = null);

	private static readonly Dictionary<uint, (uint ItemId, int Amount)> TriggerDiscardItems = new Dictionary<uint, (uint, int)>
	{
		{
			813u,
			(27850u, 1)
		},
		{
			961u,
			(36256u, 5)
		},
		{
			1189u,
			(7767u, 50)
		}
	};

	private static readonly Dictionary<string, uint> DiscardMaps = new Dictionary<string, uint>(StringComparer.Ordinal)
	{
		["雷克兰德"] = 813u,
		["厄尔庇斯"] = 961u,
		["亚克特尔树海"] = 1189u
	};

	private System.Action? releaseGathering;

	private float gounituHpMark;

	private const string BluBlizzard = "/青魔法技能 狂风暴雪";

	private const string BluSelfDestruct = "/青魔法技能 自爆";

	private const string Swiftcast = "/ac 即刻咏唱";

	private const string SheathWeapon = "/bm off";

	private const string WeaknessName = "意志薄弱";

	private static readonly Pt GounituPt = new Pt(1, 29.8f, 3.9f, 'g');

	private DateTime gounituFinishedAt;

	private bool gounituFlowOk;

	private DateTime gounituStartedAt;

	private const uint JobCulinarian = 15u;

	private const uint JobBlueMage = 36u;

	private const uint JobBotanist = 17u;

	private const uint JobWarrior = 21u;

	private static readonly Dictionary<string, HuntPrep> HuntPreps = new Dictionary<string, HuntPrep>(StringComparer.Ordinal)
	{
		["阿格拉俄珀"] = new HuntPrep(PrepKind.Pet, "朱孔雀"),
		["布弗鲁"] = new HuntPrep(PrepKind.Pet, "小巨魔"),
		["狭缝"] = new HuntPrep(PrepKind.Pet, "小异亚"),
		["伊努索奇"] = new HuntPrep(PrepKind.Pet, "蓝闪蝶"),
		["先驱勇士 阿提卡斯"] = new HuntPrep(PrepKind.Cook, "犎牛牛排"),
		["多智兽"] = new HuntPrep(PrepKind.Blu, "自爆"),
		["阿姆斯特朗"] = new HuntPrep(PrepKind.Blu, "自爆"),
		["天气预报机器人"] = new HuntPrep(PrepKind.Blu, "狂风暴雪"),
		["牛头黑神"] = new HuntPrep(PrepKind.Blu, "自爆"),
		["得到宽恕的炫学"] = new HuntPrep(PrepKind.Garden, "园艺工"),
		["顾尼图"] = new HuntPrep(PrepKind.Warrior, "战士")
	};

	private bool HasStatus(string name)
	{
		try
		{
			var localPlayer = objectTable.LocalPlayer;
			if (localPlayer == null)
			{
				return false;
			}
			ExcelSheet<Lumina.Excel.Sheets.Status> excelSheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Status>();
			if (excelSheet == null)
			{
				return false;
			}
			StatusList statusList = localPlayer.StatusList;
			for (int i = 0; i < statusList.Length; i++)
			{
				var status = statusList[i];
				if (status != null && status.StatusId != 0)
				{
					Lumina.Excel.Sheets.Status row = excelSheet.GetRow(status.StatusId);
					if (row.RowId != 0 && row.Name.ToString().Contains(name))
					{
						return true;
					}
				}
			}
		}
		catch (Exception exception)
		{
			log.Debug(exception, "[SrankFlag] 状态读取失败");
		}
		return false;
	}

	private void AtGreenPoint(Pt g, string map, uint mapId, string huntCn, System.Action next, int retry = 0, bool buffCleared = false)
	{
		float distance = YalmsTo(mapId, g.X, g.Y);
		bool arrived = huntCn == ForecasterArrival.Hunt
			? AtForecasterLanding(mapId, distance)
			: distance <= (StrictArriveHunts.Contains(huntCn) ? 10f : 25f);
		if (!arrived)
		{
			if (retry >= 2)
			{
				Print($"[{huntCn}] {g.Id} 号点几次都没飞到，跳过");
				next();
				return;
			}
			Print($"[{huntCn}] 还没到 {g.Id} 号点，保持坐骑继续寻路");
			Flag(map, g.X, g.Y);
			Sched(() =>
			{
				FlyFlagThen(() => WaitArrive(mapId, g.X, g.Y, huntCn,
					() => AtGreenPoint(g, map, mapId, huntCn, next, retry + 1), next));
			}, TimeSpan.FromMilliseconds(400L));
			return;
		}
		switch (huntCn)
		{
		case "顾尼图":
			DismountThen(() =>
			{
				GroundedThen(() =>
				{
					Print($"[{huntCn}] {g.Id} 号点 · 已到触发点，开始顾尼图触发流程");
					GounituCore();
				});
			});
			break;
		case ForecasterArrival.Hunt:
			CastForecasterAtPoint(mapId, g, next);
			break;
		case "多智兽":
		case "阿姆斯特朗":
			SelfDestructThen(huntCn, g.Id + " 号点", map, next, () =>
			{
				AtGreenPoint(g, map, mapId, huntCn, next, retry, buffCleared: true);
			});
			break;
		default:
			next();
			break;
		}
	}

	private void SelfDestructThen(string huntCn, string label, string map, System.Action next, System.Action resume, bool buffCleared = false)
	{
		bool needUniform = huntCn == "阿姆斯特朗";
		if (!buffCleared && HasStatus(WeaknessName))
		{
			Print($"[{huntCn}] {label} · 身上有「意志薄弱」，先进退副本清掉再自爆");
			WaitDutyResetThen(() =>
			{
				if (HasStatus(WeaknessName))
				{
					Print("[" + huntCn + "] 意志薄弱还在，跳过（确认 DailyRoutines 的自动进退副本是否正常工作）");
					next();
				}
				else
				{
					Print($"[{huntCn}] 意志薄弱已清掉，回到 {label} 准备自爆");
					resume();
				}
			}, map, huntCn);
			return;
		}
		DismountThen(() =>
		{
			GroundedThen(() =>
			{
				Print(needUniform ? $"[{huntCn}] {label} · 准备即刻咏唱 + 自爆（记得先穿好帝国套，判定要「穿着帝国套时 HP 归零」）" : $"[{huntCn}] {label} · 准备即刻咏唱 + 自爆");
				Sched(() =>
				{
					CastThen(Swiftcast, () => HasStatus("即刻咏唱"), () =>
					{
						Sched(() =>
						{
							CastThen(BluSelfDestruct, () =>
							{
								bool flag = false;
								try
								{
									flag = condition[ConditionFlag.Casting];
								}
								catch
								{
								}
								return flag || Dead();
							}, () =>
							{
								WaitUntilOr(Dead, () =>
								{
									AfterDeathChain(map, huntCn, next);
								}, () =>
								{
									Print(needUniform ? ("[" + huntCn + "] 自爆没生效——确认切成青魔法师并学会自爆，跳过") : ("[" + huntCn + "] 自爆没生效——确认切成青魔法师、且已经学会自爆，跳过"));
									next();
								}, 45, 200);
							}, "自爆");
						}, TimeSpan.FromMilliseconds(400L));
					}, "即刻咏唱");
				}, TimeSpan.FromMilliseconds(500L));
			});
		});
	}

	private void GounituSignal(bool ok)
	{
		gounituFinishedAt = DateTime.UtcNow;
		gounituFlowOk = ok;
	}

	private void GounituTrigger(string world)
	{
		Resume();
		string map = "黑风海";
		Pt gounituPt = GounituPt;
		Print("[顾尼图] 开始：切战士 → 传黑风海大水晶 → 飞到固定点位 (29.8, 3.9)");
		Print("[顾尼图] " + Goto(map, gounituPt.X, gounituPt.Y, world, 0, "顾尼图", nav: true, new List<Pt> { gounituPt }).Message);
	}

	private void GounituCore()
	{
		gounituStartedAt = DateTime.UtcNow;
		Print("[顾尼图] 已到触发点，开始诱钓：对身边的深海水蛭逐个丢飞斧（3 只不同的）");
		LeechLoop(3, new HashSet<ulong>());
	}

	private void LeechLoop(int remaining, HashSet<ulong> hit)
	{
		if (remaining <= 0)
		{
			ProvokeAngel();
			return;
		}
		ActOnTarget("深海水蛭", "/ac 飞斧", 20f, (IGameObject hitObj) =>
		{
			hit.Add(hitObj.EntityId);
			Print($"[顾尼图] 已打 {3 - remaining + 1}/3 只深海水蛭，等飞斧复唱");
			Sched(() =>
			{
				LeechLoop(remaining - 1, hit);
			}, TimeSpan.FromMilliseconds(5500L));
		}, 10, hit);
	}

	private void ProvokeAngel()
	{
		ActOnTarget("冰海天使", "/ac 挑衅", 25f, (IGameObject _) =>
		{
			WaitAngelGrow();
		});
	}

	private void WaitAngelGrow()
	{
		WaitUntilOr(() => TargetHasStatus("巨大化") || TargetHasStatus("最大化"), WaitAngelMax, () =>
		{
			Print("[顾尼图] 60s 没看到巨大化/最大化 buff，超时（请确认冰海天使已被挑衅）");
			GounituSignal(ok: false);
		});
	}

	private void WaitAngelMax()
	{
		Print("[顾尼图] 已出现巨大化，等待最大化");
		try
		{
			gounituHpMark = objectTable.LocalPlayer?.CurrentHp ?? 0;
		}
		catch
		{
			gounituHpMark = 0f;
		}
		WaitUntilOr(() => TargetHasStatus("最大化"), WaitAngelHit, () =>
		{
			Print("[顾尼图] 看到巨大化但 60s 没到最大化，超时");
			GounituSignal(ok: false);
		});
	}

	private void WaitAngelHit()
	{
		WaitUntilOr(() =>
		{
			float num = 0f;
			try
			{
				num = objectTable.LocalPlayer?.CurrentHp ?? 0;
			}
			catch
			{
			}
			return num > 0f && num < gounituHpMark - 1f;
		}, () =>
		{
			Say(SheathWeapon);
			Print("[顾尼图] ✅ 触发完成：已受到冰海天使口锥伤害");
			GounituSignal(ok: true);
		}, () =>
		{
			Say(SheathWeapon);
			Print("[顾尼图] 已最大化但 30s 内没检测到受击，超时（触发可能仍已完成，请确认 S 是否刷新）");
			GounituSignal(ok: false);
		}, 60);
	}

	private void ActOnTarget(string name, string action, float range, Action<IGameObject> next, int attempts = 10, HashSet<ulong>? exclude = null, bool sheatheAfter = true)
	{
		if (halted)
		{
			return;
		}
		if (attempts <= 0)
		{
			Print("[顾尼图] 多次尝试仍没找到「" + name + "」，结束本轮触发");
			Say(SheathWeapon);
			GounituSignal(ok: false);
			return;
		}
		var localPlayer = objectTable.LocalPlayer;
		var obj = FindNearestByName(name, exclude);
		if (localPlayer == null || obj == null)
		{
			Print($"[顾尼图] 暂时没找到「{name}」，1.5s 后重试（剩 {attempts - 1} 次）");
			Sched(() =>
			{
				ActOnTarget(name, action, range, next, attempts - 1, exclude);
			}, TimeSpan.FromMilliseconds(1500L));
			return;
		}
		try
		{
			targets.Target = obj;
		}
		catch
		{
		}
		float num = Vector3.Distance(localPlayer.Position, obj.Position);
		if (num > range)
		{
			Print($"[顾尼图] 「{obj.Name}」约 {num:F0} 亚尔（射程 {range:F0}），改用 /vnav movetarget 走过去");
			Say("/vnav movetarget");
			WaitUntilOr(() =>
			{
				var localPlayer2 = objectTable.LocalPlayer;
				return localPlayer2 != null && obj != null && Vector3.Distance(localPlayer2.Position, obj.Position) <= range;
			}, () =>
			{
				StopNav();
				Say(action);
				Print($"[顾尼图] 已走到「{obj.Name}」（{range:F0} 亚尔内），使用 {action}");
				if (sheatheAfter)
				{
					Say(SheathWeapon);
				}
				next(obj);
			}, () =>
			{
				StopNav();
				Say(SheathWeapon);
				Print($"[顾尼图] 走到「{obj.Name}」超时（{range:F0} 亚尔内没进去），跳过这一下继续");
				next(obj);
			}, 140, 300);
		}
		else
		{
			Say(action);
			Print($"[顾尼图] 对「{obj.Name}」（{num:F0} 亚尔）使用 {action}");
			if (sheatheAfter)
			{
				Say(SheathWeapon);
			}
			next(obj);
		}
	}

	private unsafe int HqItemCount(uint itemId)
	{
		try
		{
			InventoryManager* ptr = InventoryManager.Instance();
			if (ptr == null)
			{
				return -1;
			}
			return ptr->GetInventoryItemCount(itemId, isHq: true, checkEquipped: true, checkArmory: true, 0);
		}
		catch
		{
			return -1;
		}
	}

	private bool ArtisanBusy()
	{
		try
		{
			return pi.GetIpcSubscriber<bool>("Artisan.IsBusy")?.InvokeFunc() ?? false;
		}
		catch
		{
			return false;
		}
	}

	private void ArtisanSetEndurance(bool on)
	{
		try
		{
			pi.GetIpcSubscriber<bool, object>("Artisan.SetEnduranceStatus")?.InvokeAction(on);
		}
		catch
		{
		}
	}

	private bool GatherBuddySetAuto(bool on)
	{
		string[] array = new string[2] { "GatherBuddyReborn.SetAutoGatherEnabled", "GatherBuddy.SetAutoGatherEnabled" };
		foreach (string name in array)
		{
			try
			{
				ICallGateSubscriber<bool, object> ipcSubscriber = pi.GetIpcSubscriber<bool, object>(name);
				if (ipcSubscriber == null)
				{
					continue;
				}
				ipcSubscriber.InvokeAction(on);
				return true;
			}
			catch
			{
			}
		}
		return false;
	}

	private void CraftViaArtisan(ushort recipeId, uint itemId, int amount, string tag, System.Action then)
	{
		if(!EnsurePreparationLocation())return;
		int hqBefore;
		int gen;
		try
		{
			ICallGateSubscriber<ushort, int, object> craftSub = pi.GetIpcSubscriber<ushort, int, object>("Artisan.CraftItem");
			if (craftSub == null)
			{
				Print(tag + " 找不到 Artisan IPC（Artisan.CraftItem），请确认 Artisan 已启用，或手动制作");
				then();
				return;
			}
			if (ArtisanBusy())
			{
				Print(tag + " Artisan 正在忙别的制作，不插队，请手动处理");
				then();
				return;
			}
			hqBefore = HqItemCount(itemId);
			Print($"{tag} 调用 Artisan 自动制作：配方 {recipeId} × {amount}");
			gen = runGen;
			Sched(() =>
			{
				if (gen == runGen && !halted)
				{
					try
					{
						ownsArtisanCraft=true;
						craftSub.InvokeAction(recipeId, amount);
					}
					catch (Exception ex2)
					{
						ownsArtisanCraft=false;
						Print(tag + " Artisan 调用失败：" + ex2.Message + "，请手动制作");
						then();
						return;
					}
					Poll(0, 20);
				}
			}, TimeSpan.FromMilliseconds(100L));
		}
		catch (Exception ex)
		{
			Print(tag + " Artisan IPC 读取失败：" + ex.Message + "，请手动制作");
			then();
		}
		void Poll(int phase, int left)
		{
			Sched(() =>
			{
				if (gen == runGen && !halted)
				{
					try
					{
						bool flag = ArtisanBusy();
						if (phase == 0)
						{
							if (flag)
							{
								Poll(1, 300);
								return;
							}
							if (left <= 0)
							{
								ownsArtisanCraft = false;
								ArtisanSetEndurance(on: false);
								Print(tag + " Artisan 20 秒内没开始制作（材料不够/没启用？），请手动制作");
								then();
								return;
							}
						}
						else
						{
							if (!flag)
							{
								ownsArtisanCraft=false;
								ArtisanSetEndurance(on: false);
								int num = HqItemCount(itemId);
								Print($"{tag} Artisan 制作结束：背包 HQ {hqBefore} → {num}" + ((num > hqBefore) ? "，HQ 已做出 ✓" : "（没做出 HQ，请检查材料）"));
								then();
								return;
							}
							if (left <= 0)
							{
								ownsArtisanCraft = false;
								ArtisanSetEndurance(on: false);
								Print(tag + " Artisan 制作超过 10 分钟没结束，请手动检查");
								then();
								return;
							}
						}
					}
					catch (Exception ex2)
					{
						if (ownsArtisanCraft) ArtisanSetEndurance(false);
						ownsArtisanCraft = false;
						Print(tag + " 等 Artisan 出错：" + ex2.Message + "，请手动制作");
						then();
						return;
					}
					Poll(phase, left - 1);
				}
			}, TimeSpan.FromSeconds((phase == 0) ? 1 : 2));
		}
	}

	private void CraftStartThen(string recipeName, string tag, System.Action then)
	{
		ExcelSheet<Recipe> excelSheet = dataManager.GetExcelSheet<Recipe>();
		if (excelSheet == null)
		{
			Print(tag + " 配方表读不到，请手动制作「" + recipeName + "」");
			then();
			return;
		}
		uint num = 0u;
		uint itemId = 0u;
		foreach (Recipe item in excelSheet)
		{
			if (item.ItemResult.Value.Name.ToString().Contains(recipeName, StringComparison.Ordinal))
			{
				num = item.RowId;
				itemId = item.ItemResult.Value.RowId;
				break;
			}
		}
		if (num == 0 || num > 65535)
		{
			Print(tag + " 配方表里没找到「" + recipeName + "」（没学会？），请手动制作");
			then();
		}
		else
		{
			CraftViaArtisan((ushort)num, itemId, 1, tag, then);
		}
	}

	private void ReleaseGathering()
	{
		// Cancellation invalidates Poll, so the inventory subscription cannot rely on its last tick.
		var release = releaseGathering;
		releaseGathering = null;
		release?.Invoke();
	}

	private void GatherStrikesThen(string itemName, int strikes, string tag, System.Action then)
	{
		ReleaseGathering();
		uint itemId = 0u;
		try
		{
			ExcelSheet<Item> excelSheet = dataManager.GetExcelSheet<Item>();
			if (excelSheet != null)
			{
				foreach (Item item in excelSheet)
				{
					if (item.Name.ToString() == itemName)
					{
						itemId = item.RowId;
						break;
					}
				}
			}
		}
		catch
		{
		}
		if (itemId == 0)
		{
			Print($"{tag} 物品表里没找到「{itemName}」，请手动采集 {strikes} 次");
			then();
			return;
		}
		int count = 0;
		int gen = runGen;
		DateTime lastTick = DateTime.UtcNow;
		int lastCount = 0;
		int lastReport = 0;
		bool hinted = false;
		bool draining = false;
		int drainTries = 20;
		try
		{
			gameInventory.InventoryChanged += OnInvChanged;
		}
		catch (Exception ex)
		{
			Print($"{tag} 背包事件订阅失败：{ex.Message}，请手动采集 {strikes} 次");
			then();
			return;
		}
		Print($"{tag} 开始自动采集：目标 {itemName} × {strikes} 次（GatherBuddy 自动采集）。" + "请确认 GatherBuddy 采集清单里有该物品且数量 ≥ 999");
		bool started = false;
		releaseGathering = () =>
		{
			try
			{
				gameInventory.InventoryChanged -= OnInvChanged;
			}
			catch (Exception error)
			{
				log.Warning(error, "[SrankFlag] 取消采集计数监听失败");
			}
			if (started) GatherBuddySetAuto(on: false);
		};
		started = GatherBuddySetAuto(on: true);
		if (!started)
		{
			Print($"{tag} 调用 GatherBuddy 自动采集失败（IPC 没接上），请手动采集 {strikes} 次");
			ReleaseGathering();
			then();
			return;
		}
		Sched(() =>
		{
			if (gen == runGen)
			{
				string text = GatherBuddyAutoStatus();
				if (text.Length > 0)
				{
					Print(tag + " GatherBuddy 状态：" + text);
				}
			}
		}, TimeSpan.FromSeconds(3L));
		Poll();
		void Finish(string msg)
		{
			if (gen != runGen || halted || releaseGathering == null) return;
			ReleaseGathering();
			CloseAddonIfOpen("Gathering");
			autoGatherDoneAt = DateTime.UtcNow;
			Print(msg);
			then();
		}
		void OnInvChanged(IReadOnlyCollection<InventoryEventArgs> events)
		{
			if (gen != runGen)
			{
				return;
			}
			foreach (InventoryEventArgs @event in events)
			{
				if (@event != null && @event.Item.ItemId == itemId)
				{
					if (@event.Type == GameInventoryEvent.Added)
					{
						count++;
						break;
					}
					if (@event.Type == GameInventoryEvent.Changed && @event is InventoryItemChangedArgs inventoryItemChangedArgs && inventoryItemChangedArgs.Item.Quantity > inventoryItemChangedArgs.OldItemState.Quantity)
					{
						count++;
						break;
					}
				}
			}
		}
		void Poll()
		{
			Sched(() =>
			{
				try
				{
					if (count >= strikes)
					{
						draining = true;
					}
					bool flag = false;
					try
					{
						AtkUnitBasePtr addonByName = gameGui.GetAddonByName("Gathering");
						flag = !addonByName.IsNull && addonByName.IsVisible;
					}
					catch
					{
					}
					if (draining)
					{
						if (!flag || drainTries <= 0)
						{
							Finish($"{tag} 采集完成：已采 {itemName} {count} 次（≥{strikes}）✓");
							return;
						}
						drainTries--;
					}
					DateTime utcNow = DateTime.UtcNow;
					if (count != lastCount)
					{
						lastCount = count;
						lastTick = utcNow;
						hinted = false;
					}
					if (count > 0 && count / 10 != lastReport / 10)
					{
						lastReport = count;
						Print($"{tag} 采集进度：{count}/{strikes} 次");
					}
					if ((utcNow - lastTick).TotalMinutes >= 5.0 && !hinted)
					{
						hinted = true;
						Print(tag + " 5 分钟没有采到 " + itemName + "：检查 GatherBuddy 采集清单里有没有它（数量 ≥ 999）、当前是不是园艺工");
					}
					if ((utcNow - lastTick).TotalMinutes >= 40.0)
					{
						Finish($"{tag} 自动采集超时（只采到 {count}/{strikes} 次），退出并继续，剩下的请手动补");
						return;
					}
				}
				catch (Exception ex2)
				{
					Finish(tag + " 采集计数出错：" + ex2.Message + "，退出自动采集");
					return;
				}
				Poll();
			}, TimeSpan.FromSeconds(2L));
		}
	}

	private unsafe bool CloseAddonIfOpen(string addonName)
	{
		try
		{
			AtkUnitBasePtr addonByName = gameGui.GetAddonByName(addonName);
			if (addonByName.IsNull || !addonByName.IsVisible)
			{
				return false;
			}
			AtkUnitBase* address = (AtkUnitBase*)addonByName.Address;
			if (address == null)
			{
				return false;
			}
			address->Close(fireCallback: true);
			return true;
		}
		catch
		{
			return false;
		}
	}

	private string GatherBuddyAutoStatus()
	{
		string[] array = new string[2] { "GatherBuddyReborn.", "GatherBuddy." };
		foreach (string text in array)
		{
			try
			{
				bool flag = pi.GetIpcSubscriber<bool>(text + "IsAutoGatherEnabled").InvokeFunc();
				return string.Concat(str2: pi.GetIpcSubscriber<string>(text + "GetAutoGatherStatusText").InvokeFunc(), str0: flag ? "已开启" : "未开启", str1: " / ");
			}
			catch
			{
			}
		}
		return string.Empty;
	}

	private IGameObject? FindNearestByName(string name, HashSet<ulong>? exclude = null, float maxDist = float.MaxValue)
	{
		try
		{
			var localPlayer = objectTable.LocalPlayer;
			if (localPlayer == null)
			{
				return null;
			}
			IGameObject? result = null;
			float num = float.MaxValue;
			foreach (IGameObject item in objectTable)
			{
				if (item != null && (exclude == null || !exclude.Contains(item.EntityId)) && (item.Name?.ToString() ?? string.Empty).Contains(name, StringComparison.OrdinalIgnoreCase))
				{
					float num2 = Vector3.Distance(localPlayer.Position, item.Position);
					if (!(num2 > maxDist) && num2 < num)
					{
						num = num2;
						result = item;
					}
				}
			}
			return result;
		}
		catch
		{
			return null;
		}
	}

	private IGameObject? CurrentTargetObj()
	{
		try
		{
			var localPlayer = objectTable.LocalPlayer;
			if (localPlayer == null)
			{
				return null;
			}
			ulong tid = localPlayer.TargetObjectId;
			if (tid == 0L)
			{
				return null;
			}
			return objectTable.FirstOrDefault((IGameObject o) => o != null && o.EntityId == tid);
		}
		catch
		{
			return null;
		}
	}

	private bool TargetHasStatus(string name)
	{
		try
		{
			if (!(CurrentTargetObj() is IBattleChara battleChara))
			{
				return false;
			}
			StatusList statusList = battleChara.StatusList;
			ExcelSheet<Lumina.Excel.Sheets.Status> excelSheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Status>();
			if (excelSheet == null)
			{
				return false;
			}
			for (int i = 0; i < statusList.Length; i++)
			{
				var status = statusList[i];
				if (status != null && status.StatusId != 0)
				{
					Lumina.Excel.Sheets.Status row = excelSheet.GetRow(status.StatusId);
					if (row.RowId != 0 && row.Name.ToString().Contains(name))
					{
						return true;
					}
				}
			}
		}
		catch
		{
		}
		return false;
	}

	private bool Dead()
	{
		try
		{
			if (condition[ConditionFlag.Unconscious])
			{
				return true;
			}
			var localPlayer = objectTable.LocalPlayer;
			return localPlayer != null && localPlayer.CurrentHp == 0;
		}
		catch
		{
			return false;
		}
	}

	private void GroundedThen(System.Action then)
	{
		int tries = 0;
		Sched(Tick, TimeSpan.FromMilliseconds(150L));
		void Tick()
		{
			bool flag = false;
			try
			{
				flag = condition[ConditionFlag.InFlight] || condition[ConditionFlag.Jumping];
			}
			catch
			{
			}
			if (!flag || ++tries > 20)
			{
				then();
			}
			else
			{
				Sched(Tick, TimeSpan.FromMilliseconds(200L));
			}
		}
	}

	private void ConfirmReturnThen(string map, string huntCn, System.Action then)
	{
		bool wasDead = false;
		int left = 240;
		Sched(Tick, TimeSpan.FromMilliseconds(400L));
		void Tick()
		{
			try
			{
				if (Dead())
				{
					if (!wasDead)
					{
						Print("[" + huntCn + "] 已倒地，等「返回大水晶」弹窗");
					}
					wasDead = true;
					ClickYesNo("SelectYesno");
				}
				else if (wasDead && !IsZoning())
				{
					if (!InMap(map))
					{
						AetheryteHit? aetheryteHit = NearestAetheryte(map, 0f, 0f, huntCn);
						if (aetheryteHit.HasValue)
						{
							AetheryteHit valueOrDefault = aetheryteHit.GetValueOrDefault();
							Print($"[{huntCn}] 复活后不在「{map}」——不用改返回点，直接传本图大水晶，继续下一个绿点");
							TeleportConfirmed(valueOrDefault, map, CurrentWorldName(), () =>
							{
								Print($"[{huntCn}] 已传回「{map}」大水晶，继续下一个绿点");
								then();
							});
						}
						else
						{
							AbortTravel($"复活后不在「{map}」，找不到已解锁的大水晶");
						}
					}
					else
					{
						Print("[" + huntCn + "] 已在本图复活，继续下一个绿点");
						then();
					}
					return;
				}
			}
			catch
			{
			}
			if (--left > 0)
			{
				Sched(Tick, TimeSpan.FromMilliseconds(250L));
			}
			else
			{
				AbortTravel("等待复活超时：" + huntCn);
			}
		}
	}

	private unsafe void ClickYesNo(string addonName)
	{
		try
		{
			AddonSelectYesno* addonByName = gameGui.GetAddonByName<AddonSelectYesno>(addonName);
			if (addonByName != null && addonByName->IsVisible)
			{
				addonByName->FireCallbackInt(0);
			}
		}
		catch
		{
		}
	}

	private void AfterDeathChain(string map, string huntCn, System.Action next)
	{
		ConfirmReturnThen(map, huntCn, () =>
		{
			WaitDutyResetThen(next, map, huntCn);
		});
	}

	private void WaitDutyResetThen(System.Action then, string map = "", string huntCn = "")
	{
		Print("[意志薄弱] /pdr joinexitduty：进退副本一次");
		Say("/pdr joinexitduty");
		int ticks = 0;
		bool sawDuty = false;
		bool sawBusy = false;
		int quiet = 0;
		bool warned = false;
		Sched(Tick, TimeSpan.FromMilliseconds(800L));
		void Tick()
		{
			bool flag = false;
			bool flag2 = false;
			try
			{
				flag = condition[ConditionFlag.BoundByDuty];
				flag2 = flag || condition[ConditionFlag.BetweenAreas];
			}
			catch
			{
			}
			if (flag)
			{
				sawDuty = true;
			}
			if (flag2)
			{
				if (!sawBusy)
				{
					Print("[意志薄弱] 已进本，等它退出");
				}
				sawBusy = true;
				quiet = 0;
			}
			else if (sawBusy)
			{
				quiet++;
				if (quiet >= 12)
				{
					Print("[意志薄弱] 已出本，继续");
					ResumeAfterDutyThen(map, huntCn, then);
					return;
				}
			}
			ticks++;
			if (!sawBusy && ticks == 120 && !warned)
			{
				warned = true;
				Print("[意志薄弱] 60 秒还没进本——确认 DailyRoutines 的「自动进退副本」模块是开着的");
			}
			if (!sawBusy && ticks > 180)
			{
				Print("[意志薄弱] 90 秒还没进本，这次进退副本跳过");
				ResumeAfterDutyThen(map, huntCn, then);
			}
			else if (ticks > 960)
			{
				Print(sawDuty ? "[意志薄弱] 8 分钟还没退出副本，先继续下一个绿点" : "[意志薄弱] 8 分钟没等到进退副本完成，先继续下一个绿点");
				ResumeAfterDutyThen(map, huntCn, then);
			}
			else
			{
				Sched(Tick, TimeSpan.FromMilliseconds(500L));
			}
		}
	}

	private void ResumeAfterDutyThen(string map, string huntCn, System.Action then)
	{
		if (string.IsNullOrWhiteSpace(map))
		{
			then();
			return;
		}
		int ticks = 0;
		Sched(Tick, TimeSpan.FromMilliseconds(200L));
		void Tick()
		{
			bool flag = false;
			bool flag2 = false;
			bool flag3 = false;
			try
			{
				flag = InMap(map);
				flag2 = IsZoning() || condition[ConditionFlag.BoundByDuty];
				flag3 = !flag2 && !Dead() && (Mounted() || CanMountNow());
			}
			catch
			{
			}
			if (flag & flag3)
			{
				Print("[" + huntCn + "] 出本后已在本图落地，马上飞下一个触发点");
				then();
			}
			else
			{
				if (!flag && !flag2 && ticks >= 4)
				{
					AetheryteHit? aetheryteHit = NearestAetheryte(map, 0f, 0f, huntCn);
					if (aetheryteHit.HasValue)
					{
						AetheryteHit valueOrDefault = aetheryteHit.GetValueOrDefault();
						Print($"[{huntCn}] 退本后不在「{map}」，直接传本图大水晶（不用改返回点）");
						TeleportConfirmed(valueOrDefault, map, CurrentWorldName(), then);
					}
					else AbortTravel("退本后找不到已解锁的大水晶：" + map);
					return;
				}
				if (++ticks > 60)
				{
					AbortTravel("退本后未就绪：" + huntCn);
				}
				else
				{
					Sched(Tick, TimeSpan.FromMilliseconds(500L));
				}
			}
		}
	}

	private void RunPrepThen(string huntCn, System.Action then)
	{
		if (string.IsNullOrEmpty(huntCn) || huntCn == "天气预报机器人" || !HuntPreps.TryGetValue(huntCn, out var prep))
		{
			then();
			return;
		}
		DismountThen(() =>
		{
			switch (prep.Kind)
			{
			case PrepKind.Cook:
				Print("[" + huntCn + "] 切烹调师：触发要制作" + prep.Arg);
				SwitchJobThen(JobCulinarian, "烹调师", () =>
				{
					CraftStartThen(prep.Arg, "[" + huntCn + "]", () =>
					{
						System.Action cont = then;
						int rounds = 4;
						bool logged = false;
						Sched(CloseCraft, TimeSpan.FromMilliseconds(600L));
						void CloseCraft()
						{
							if ((CloseAddonIfOpen("Synthesis") | CloseAddonIfOpen("SynthesisSimple") | CloseAddonIfOpen("RecipeNote")) && !logged)
							{
								logged = true;
								Print("[" + huntCn + "] 已自动退出制作菜单");
							}
							if (--rounds > 0)
							{
								Sched(CloseCraft, TimeSpan.FromMilliseconds(400L));
							}
							else
							{
								autoRouteDoneAt = DateTime.UtcNow;
								cont();
							}
						}
					});
				});
				break;
			case PrepKind.Blu:
				Print("[" + huntCn + "] 切青魔法师：触发要用" + prep.Arg);
				SwitchJobThen(JobBlueMage, "青魔法师", then);
				break;
			case PrepKind.Garden:
				Print("[" + huntCn + "] 切园艺工：交给 GatherBuddy 自动采「矮人棉」");
				if (huntCn == "得到宽恕的炫学")
				{
					SwitchJobThen(JobBotanist, "园艺工", () =>
					{
						GatherStrikesThen("矮人棉", 300, "[" + huntCn + "]", then);
					});
				}
				else
				{
					SwitchJobThen(JobBotanist, "园艺工", then);
				}
				break;
			case PrepKind.Warrior:
				Print("[" + huntCn + "] 切战士：触发要用战士");
				SwitchJobThen(JobWarrior, "战士", then);
				break;
			default:
				PetSummonThen(huntCn, prep.Arg, then);
				break;
			}
		});
	}

	private uint CurrentJobId()
	{
		try
		{
			return objectTable.LocalPlayer?.ClassJob.RowId ?? 0;
		}
		catch
		{
			return 0u;
		}
	}

	private void SwitchJobThen(uint jobId, string label, System.Action then)
	{
		if (CurrentJobId() == jobId)
		{
			then();
			return;
		}
		int num = FindGearsetIndex(jobId);
		string? byIndex = num >= 0 ? "/gs change " + (num + 1) : null;
		string byName = "/gs change " + label;
		string first = byIndex ?? byName;
		Say(first);
		log.Info($"[SrankFlag] 触发前置：{first}（目标 {label}，查到套装 " + ((num >= 0) ? $"#{num + 1}" : "未找到") + "）");
		WaitUntilOr(() => CurrentJobId() == jobId, then, () =>
		{
			if (byIndex == null)
			{
				AutoPrepFail(label, first, then);
			}
			else
			{
				Say(byName);
				log.Info("[SrankFlag] 触发前置：序号没切成，改按名字 " + byName);
				WaitUntilOr(() => CurrentJobId() == jobId, then, () =>
				{
					AutoPrepFail(label, first + " → " + byName, then);
				}, 12, 250);
			}
		}, 20, 250);
	}

	private void AutoPrepFail(string label, string cmds, System.Action then)
	{
		string text = $"[{label}] 换装失败（已试 {cmds}）";
		if (autoRunning)
		{
			autoPrepFailed = true;
			Print(text + "，判定触发失败，去下一只");
		}
		else
		{
			Print(text + "；手动模式仍继续触发动作");
			then();
		}
	}

	private unsafe int FindGearsetIndex(uint jobId)
	{
		try
		{
			RaptureGearsetModule* ptr = RaptureGearsetModule.Instance();
			if (ptr == null)
			{
				return -1;
			}
			for (int i = 0; i < 100; i++)
			{
				RaptureGearsetModule.GearsetEntry* gearset = ptr->GetGearset(i);
				if (gearset != null && gearset->ClassJob == jobId)
				{
					return i;
				}
			}
		}
		catch
		{
		}
		return -1;
	}

	private unsafe void PetSummonThen(string huntCn, string petName, System.Action then)
	{
		try
		{
			uint num = FindMinionId(petName);
			if (num == 0)
			{
				Print($"[{huntCn}] 找不到宠物「{petName}」，跳过召唤");
				then();
				return;
			}
			UIState* ptr = UIState.Instance();
			if (ptr == null || !ptr->IsCompanionUnlocked(num))
			{
				Print($"[{huntCn}] 宠物「{petName}」还没解锁，跳过召唤");
				then();
				return;
			}
			ActionManager* ptr2 = ActionManager.Instance();
			if (ptr2 == null)
			{
				then();
				return;
			}
			if (ptr2->GetActionStatus(ActionType.Companion, num, 3758096384uL, checkRecastActive: true, checkCastingActive: true, null) != 0)
			{
				Print($"[{huntCn}] 宠物「{petName}」现在召不出来（战斗中或冷却）");
				then();
				return;
			}
			ptr2->UseAction(ActionType.Companion, num, 3758096384uL, 0u, ActionManager.UseActionMode.None, 0u, null);
			Print($"[{huntCn}] 已召唤宠物「{petName}」");
			log.Info($"[SrankFlag] 触发前置：召唤宠物 {petName}(#{num})");
		}
		catch
		{
		}
		Sched(then, TimeSpan.FromMilliseconds(1000L));
	}

	private uint FindMinionId(string name)
	{
		try
		{
			ExcelSheet<Companion> excelSheet = dataManager.GetExcelSheet<Companion>();
			if (excelSheet == null)
			{
				return 0u;
			}
			string text = Normalize(name);
			foreach (Companion item in excelSheet)
			{
				if (Normalize(item.Singular.ToString()) == text)
				{
					return item.RowId;
				}
			}
		}
		catch
		{
		}
		return 0u;
	}

	private void WaitUntilOr(Func<bool> cond, System.Action then, System.Action? giveUp, int tries = 120, int intervalMs = 500)
		=> travelSchedule.WaitUntil(cond, then, giveUp, tries, intervalMs);

	private void CastThen(string cmd, Func<bool> took, System.Action after, string dbg)
	{
		int tries = 0;
		Step();
		void Step()
		{
			Print($"[触发] 尝试释放{dbg}（第 {tries + 1} 次）");
			Say(cmd);
			Sched(() =>
			{
				bool confirmed;
				try { confirmed = took(); }
				catch { confirmed = false; }
				if (confirmed)
				{
					after();
					return;
				}
				if (++tries >= 27)
				{
					Print("[触发] " + dbg + " 3 秒内未确认生效，继续（交给死亡监控兜底）");
					after();
				}
				else
				{
					Step();
				}
			}, TimeSpan.FromMilliseconds(110L));
		}
	}

	private unsafe DiscardResult DiscardTrigger()
	{
		uint territoryType = clientState.TerritoryType;
		if (!TriggerDiscardItems.TryGetValue(territoryType, out (uint, int) value))
		{
			Print($"当前地图（territory {territoryType}）没有需要自动丢弃的触发道具。");
			return new DiscardResult(Ok: false, $"当前地图不支持自动丢弃（territory {territoryType}）");
		}
		if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
		{
			return new DiscardResult(Ok: false, "正在过图，等落地再试");
		}
		InventoryManager* ptr = InventoryManager.Instance();
		if (ptr == null)
		{
			return new DiscardResult(Ok: false, "背包系统未就绪");
		}
		uint item = value.Item1;
		int amount = value.Item2;
		(InventoryType, short, int) tuple = BuildStacks(ptr, item).FirstOrDefault(((InventoryType Type, short Slot, int Quantity) s) => s.Quantity >= amount);
		if (tuple.Item3 < amount)
		{
			Print($"背包里「{item}」不够 {amount} 个，无法按组丢弃。");
			return new DiscardResult(Ok: false, $"数量不足（需要 {amount} 个）");
		}
		if (tuple.Item3 > amount)
		{
			if (ptr->SplitItem(tuple.Item1, (ushort)tuple.Item2, amount) != 0)
			{
				Print("拆分失败（背包可能满了）。");
				return new DiscardResult(Ok: false, "拆分失败（背包可能满了）");
			}
			(InventoryType, short, int) tuple2 = BuildStacks(ptr, item).FirstOrDefault(((InventoryType Type, short Slot, int Quantity) s) => s.Quantity == amount);
			if (tuple2.Item3 != amount)
			{
				return new DiscardResult(Ok: false, "拆分后没找到整组，请手动检查背包");
			}
			tuple = tuple2;
		}
		if (ptr->DiscardItem(tuple.Item1, (ushort)tuple.Item2) != 0)
		{
			return new DiscardResult(Ok: false, "丢弃失败");
		}
		Print($"已整组丢弃「{item}」×{amount}。");
		return new DiscardResult(Ok: true, $"已整组丢弃 ×{amount}");
	}

	private unsafe List<(InventoryType Type, short Slot, int Quantity)> BuildStacks(InventoryManager* mgr, uint itemId)
	{
		List<(InventoryType, short, int)> list = new List<(InventoryType, short, int)>();
		InventoryType[] array = new InventoryType[4]
		{
			InventoryType.Inventory1,
			InventoryType.Inventory2,
			InventoryType.Inventory3,
			InventoryType.Inventory4
		};
		foreach (InventoryType inventoryType in array)
		{
			InventoryContainer* inventoryContainer = mgr->GetInventoryContainer(inventoryType);
			if (inventoryContainer == null)
			{
				continue;
			}
			for (int j = 0; j < inventoryContainer->Size; j++)
			{
				ref InventoryItem reference = ref inventoryContainer->Items[j];
				if (reference.ItemId == itemId)
				{
					list.Add((reference.GetInventoryType(), reference.Slot, reference.Quantity));
				}
			}
		}
		return list;
	}

	private void PrintWeeEa()
	{
		var result = QueryWeeEa(includeOwners: true);
		Print(result.Names.Count == 0 ? result.Message : result.Message + "。已识别主人：" + string.Join("、", result.Names));
	}

	private WeeEaResult QueryWeeEa(bool includeOwners)
	{
		uint territoryType = clientState.TerritoryType;
		if (territoryType != WeeEaCensus.Territory)
			return new(false, $"当前不在小异亚地图（territory {territoryType}，需在 960）", []);
		if (!clientState.IsLoggedIn || IsZoning() || objectTable.LocalPlayer is not { } local)
			return new(false, "等待本地玩家落地", []);

		var census = new WeeEaCensus(local.Position, includeOwners);
		Dictionary<uint, IPlayerCharacter>? players = includeOwners ? [] : null;
		foreach (var obj in objectTable)
		{
			if (obj == null || obj.Address == 0) continue;
			if (obj.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Companion)
			{
				uint id = obj.BaseId;
				census.Observe(obj.Position, id, id == 0 ? obj.Name.TextValue : null, includeOwners ? obj.OwnerId : 0);
			}
			else if (players != null && obj is IPlayerCharacter player) players[player.EntityId] = player;
		}
		List<string> names = players == null ? [] : census.KnownOwners(id =>
		{
			if (!players.TryGetValue(id, out var owner) || owner.Name.TextValue is not { Length: > 0 } name) return null;
			string? world = owner.HomeWorld.ValueNullable?.Name.ExtractText();
			return string.IsNullOrEmpty(world) ? name : $"{name}@{world}";
		});
		return new(true, $"附近 10 米 · 小异亚 {census.WeeEaCount} 只 · 其他随从 {census.OtherCount} 只", names, census.WeeEaCount, census.OtherCount);
	}
}
