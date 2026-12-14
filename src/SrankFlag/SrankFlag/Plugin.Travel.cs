using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace SrankFlag;

public sealed partial class Plugin
{
	private readonly record struct FlagResult(bool Ok, string Message, uint TerritoryId = 0u, uint MapId = 0u);

	private readonly record struct GotoResult(bool Ok, string Message);

	private readonly record struct AetheryteHit(string Name, float X, float Y, double Dist, uint Id = 0, uint Territory = 0);

	private static readonly Dictionary<string, string> HuntAetheryte = new Dictionary<string, string>(StringComparer.Ordinal)
	{
		["山谢亚"] = "谢申|青磷",
		["得到宽恕的炫学"] = "图姆拉"
	};

	private readonly TravelSchedule travelSchedule;
	private int runGen => travelSchedule.Generation;
	private bool halted => travelSchedule.Halted;

	private const float TeleportCostYalms = 170f;

	private const float StrictArriveYalms = 5f;

	private static readonly HashSet<string> StrictArriveHunts = new HashSet<string>(StringComparer.Ordinal) { "多智兽", "阿姆斯特朗" };

	private const string DefaultMountCmd = "/gaction 随机坐骑";

	private const string FallbackMountCmd = "/mount 专属陆行鸟";

	private FlagResult Flag(string mapName, float x, float y)
	{
		if (!TryResolveZone(mapName, out uint territoryId, out uint mapId, out string resolved))
		{
			List<string> list = SearchZones(mapName, 4);
			string text = ((list.Count > 0) ? ("（相近：" + string.Join("、", list) + "）") : string.Empty);
			return new FlagResult(Ok: false, "找不到地图「" + mapName + "」" + text);
		}
		framework.RunOnFrameworkThread(() =>
		{
			try
			{
				MapLinkPayload mapLink = new MapLinkPayload(territoryId, mapId, x, y);
				gameGui.OpenMapWithMapLink(mapLink);
			}
			catch (Exception ex)
			{
				log.Error(ex, "[SrankFlag] OpenMapWithMapLink failed");
				try
				{
					chatGui.PrintError("[魔法水桶] 开图失败：" + ex.Message);
				}
				catch
				{
				}
			}
		});
		return new FlagResult(Ok: true, $"已开图插旗：{resolved} ({x:0.0}, {y:0.0})", territoryId, mapId);
	}

	private void FlagAetheryte(string mapName, string huntCn)
	{
		if (!TryResolveZone(mapName, out uint _, out uint mapId, out string resolved))
		{
			Print("[魔法水桶] 找不到地图「" + mapName + "」");
			return;
		}
		Lumina.Excel.Sheets.Map? map = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>()?.GetRow(mapId);
		if (!map.HasValue || map.Value.RowId == 0)
		{
			Print("[魔法水桶] 找不到地图行「" + resolved + "」");
			return;
		}
		List<(string, float, float)> list = AetherytesOnMap(map.Value);
		if (list.Count == 0)
		{
			Print("[魔法水桶] 「" + resolved + "」没有已解锁的大水晶，无法插旗");
			return;
		}
		var target = list[0];
		if (HuntAetheryte.TryGetValue(huntCn, out var value))
		{
			string[] wants = (from x in value.Split('|').Select(Normalize)
				where x.Length > 0
				select x).ToArray();
			target = list.FirstOrDefault(a => wants.Any(w => Normalize(a.Item1).Contains(w)), target);
		}
		Print(Flag(resolved, target.Item2, target.Item3).Message);
	}

	private bool TryResolveZone(string mapName, out uint territoryId, out uint mapId, out string resolved)
	{
		territoryId = 0u;
		mapId = 0u;
		resolved = mapName;
		string text = Normalize(mapName);
		if (text.Length == 0)
		{
			return false;
		}
		ExcelSheet<Lumina.Excel.Sheets.Map> excelSheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>();
		if (excelSheet != null)
		{
			Lumina.Excel.Sheets.Map? map = null;
			foreach (Lumina.Excel.Sheets.Map item in excelSheet)
			{
				string text2 = SafeMapName(item);
				if (text2.Length != 0 && item.TerritoryType.RowId != 0)
				{
					string text3 = Normalize(text2);
					if (text3 == text)
					{
						mapId = item.RowId;
						territoryId = item.TerritoryType.RowId;
						resolved = text2;
						return true;
					}
					if (!map.HasValue && text3.Contains(text, StringComparison.Ordinal))
					{
						map = item;
					}
				}
			}
			if (map.HasValue)
			{
				Lumina.Excel.Sheets.Map valueOrDefault = map.GetValueOrDefault();
				mapId = valueOrDefault.RowId;
				territoryId = valueOrDefault.TerritoryType.RowId;
				resolved = SafeMapName(valueOrDefault);
				return true;
			}
		}
		ExcelSheet<TerritoryType> excelSheet2 = dataManager.GetExcelSheet<TerritoryType>();
		if (excelSheet2 == null)
		{
			return false;
		}
		foreach (TerritoryType item2 in excelSheet2)
		{
			string text4 = SafePlaceName(item2);
			if (text4.Length != 0 && item2.Map.RowId != 0 && Normalize(text4) == text)
			{
				territoryId = item2.RowId;
				mapId = item2.Map.RowId;
				resolved = text4;
				return true;
			}
		}
		return false;
	}

	private GotoResult Goto(string map, float x, float y, string world, int line, string huntCn = "",
		bool nav = false, List<Pt>? route = null, bool fromQueue = false)
	{
		BeginTravel(fromQueue);
		var flag = Flag(map, x, y);
		if (!flag.Ok) return new(false, flag.Message);
		var destination = route is { Count: > 0 } && !HuntAetheryte.ContainsKey(huntCn)
			? AetheryteForRoute(map, route) : null;
		destination ??= NearestAetheryte(map, x, y, huntCn);
		return TravelAndPrepare(destination, map, world, huntCn, expectedWorld =>
		{
			if (line > 0) Say("/pdr insc " + line);
			if (!nav) return;

			// An instance switch may start before or during the mount callback.
			// Keep the queue monitor out of its retry path until loading is over.
			WhenReady(() => WaitNavReadyThen(() => MountUpThen(() => WhenReady(StartRoute))));

			bool Ready() => AtTravelDestination(expectedWorld, map) &&
				(line <= 0 || Math.Max(1u, clientState.Instance) == line);

			void WhenReady(System.Action next)
			{
				if (fromQueue && autoRouteStarted) return;
				if (Ready())
				{
					next();
					return;
				}
				travelPreparationPending = true;
				WaitUntilOr(Ready, () =>
				{
					travelPreparationPending = false;
					next();
				}, () => AbortTravel("巡点前未能确认目标服务器、地图或分线"), 120, 250);
			}

			void StartRoute()
			{
				if (route is { Count: > 0 }) StartGreenRoute(map, route, huntCn);
				else Say("/vnav flyflag");
			}
		});
	}

	private int HuntLineOverride(string huntEn, string world)
	{
		if (string.IsNullOrEmpty(world) || string.IsNullOrEmpty(huntEn))
		{
			return 0;
		}
		string text = srankData?.dcs?.FirstOrDefault((SnapshotData x) => x.worlds.Contains(world, StringComparer.OrdinalIgnoreCase))?.dc ?? "";
		if (huntEn == "Atticus the Primogenitor" && (text == "猫小胖" || text == "陆行鸟"))
		{
			return 2;
		}
		return 0;
	}

	private void StartGreenRoute(string map, List<Pt> pts, string huntCn)
	{
		// A navigation retry and the original mount callback can arrive in either order.
		if (autoRunning && autoRouteStarted) return;
		autoRouteStarted = true;
		if (!TryResolveZone(map, out uint _, out uint mapId, out string _) || pts.Count == 0)
		{
			WaitNavReadyThen(() =>
			{
				Say("/vnav flyflag");
			});
			return;
		}
		Print($"[{huntCn}] 开始巡绿点：共 {pts.Count} 个");
		Lumina.Excel.Sheets.Map mapRow = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>()?.GetRow(mapId) ?? default(Lumina.Excel.Sheets.Map);
		ushort sizeFactor = (ushort)((mapRow.RowId != 0) ? mapRow.SizeFactor : 100);
		List<(string Name, float X, float Y)> aets = ((mapRow.RowId != 0) ? AetherytesOnMap(mapRow) : new List<(string, float, float)>());
		List<Pt> left = new List<Pt>(pts);
		int done = 0;
		Step();
		void Step()
		{
			Pt g;
			if (left.Count == 0)
			{
				autoRouteDoneAt = DateTime.UtcNow;
				Print($"[{huntCn}] 绿点已全部逐个试完（{pts.Count} 个），没刷出来就换下一只 S");
			}
			else
			{
				int index = 0;
				float num = float.MaxValue;
				for (int i = 0; i < left.Count; i++)
				{
					float num2 = YalmsTo(mapId, left[i].X, left[i].Y);
					if (num2 < num)
					{
						num = num2;
						index = i;
					}
				}
				g = left[index];
				if (autoRunning) autoRouteTarget = (mapId, g);
				left.RemoveAt(index);
				done++;
				float distance = YalmsTo(mapId, g.X, g.Y);
				bool alreadyThere = huntCn == ForecasterArrival.Hunt
					? !condition[ConditionFlag.InFlight] && AtForecasterLanding(mapId, distance)
					: distance <= (StrictArriveHunts.Contains(huntCn) ? StrictArriveYalms : 12f);
				if (alreadyThere)
				{
					AtGreenPoint(g, map, mapId, huntCn, Step);
				}
				else
				{
					Print($"[{huntCn}] 去 {g.Id} 号点（{done}/{pts.Count}，后面还剩 {left.Count} 个待试）");
					Flag(map, g.X, g.Y);
					float curD = YalmsTo(mapId, g.X, g.Y);
					(string Name, float X, float Y, float Dist)? near = null;
					foreach (var item in aets)
					{
						float num4 = YalmsBetween((int)sizeFactor, item.X, item.Y, g.X, g.Y);
						if (!near.HasValue || num4 < near.Value.Dist)
						{
							near = (item.Name, item.X, item.Y, num4);
						}
					}
					Sched(() =>
					{
						if (near is not { } a2 || a2.Dist + TeleportCostYalms >= curD)
						{
							Fly();
						}
						else
						{
							Print($"[{huntCn}] {g.Id} 号点离「{a2.Name}」{a2.Dist:F0} 亚尔（从这儿飞要 {curD:F0} 亚尔），先传大水晶");
							TeleportConfirmed(new AetheryteHit(a2.Name, a2.X, a2.Y, a2.Dist), map, CurrentWorldName(), Fly);
						}
					}, TimeSpan.FromMilliseconds(600L));
				}
			}
			void Fly()
			{
				FlyFlagThen(() =>
				{
					WaitArrive(mapId, g.X, g.Y, huntCn, () => AtGreenPoint(g, map, mapId, huntCn, Step), () =>
					{
						Print($"[{huntCn}] 未能抵达 {g.Id} 号点，继续巡下一个点");
						Step();
					});
				});
			}
		}
	}

	private float YalmsTo(uint mapId, float x, float y)
	{
		try
		{
			(float, float)? tuple = PlayerMapCoords(mapId);
			if (tuple.HasValue)
			{
				(float, float) valueOrDefault = tuple.GetValueOrDefault();
				Lumina.Excel.Sheets.Map map = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>()?.GetRow(mapId) ?? default(Lumina.Excel.Sheets.Map);
				if (map.RowId == 0)
				{
					return float.MaxValue;
				}
				return YalmsBetween((int)map.SizeFactor, valueOrDefault.Item1, valueOrDefault.Item2, x, y);
			}
			return float.MaxValue;
		}
		catch
		{
			return float.MaxValue;
		}
	}

	private (float X, float Y)? PlayerMapCoords(uint mapId)
	{
		try
		{
			var localPlayer = objectTable.LocalPlayer;
			if (localPlayer == null)
			{
				return null;
			}
			Lumina.Excel.Sheets.Map map = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>()?.GetRow(mapId) ?? default(Lumina.Excel.Sheets.Map);
			if (map.RowId == 0)
			{
				return null;
			}
			return (MapUtil.ConvertWorldCoordXZToMapCoord(localPlayer.Position.X, map.SizeFactor, map.OffsetX), MapUtil.ConvertWorldCoordXZToMapCoord(localPlayer.Position.Z, map.SizeFactor, map.OffsetY));
		}
		catch
		{
			return null;
		}
	}

	private static float YalmsBetween(float sizeFactor, float x1, float y1, float x2, float y2)
	{
		float num = x1 - x2;
		float num2 = y1 - y2;
		return MathF.Sqrt(num * num + num2 * num2) * sizeFactor / 2f;
	}

	private List<(string Name, float X, float Y)> AetherytesOnMap(Lumina.Excel.Sheets.Map mapRow)
	{
		List<(string, float, float)> list = new List<(string, float, float)>();
		try
		{
			ExcelSheet<Lumina.Excel.Sheets.Aetheryte> excelSheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>();
			SubrowExcelSheet<MapMarker> subrowExcelSheet = dataManager.GetSubrowExcelSheet<MapMarker>();
			if (excelSheet == null || subrowExcelSheet == null)
			{
				return list;
			}
			HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
			float num = (float)(int)mapRow.SizeFactor / 100f;
			foreach (SubrowCollection<MapMarker> item in subrowExcelSheet)
			{
				foreach (MapMarker item2 in item)
				{
					if (item2.DataType != 3 || item2.DataKey.RowId == 0)
					{
						continue;
					}
					Lumina.Excel.Sheets.Aetheryte row;
					try
					{
						row = excelSheet.GetRow(item2.DataKey.RowId);
					}
					catch
					{
						continue;
					}
					if (row.RowId != 0 && row.IsAetheryte && row.Map.RowId == mapRow.RowId)
					{
						string text = SafePlaceNameFrom(row);
						if (!string.IsNullOrEmpty(text) && hashSet.Add(text) && AetheryteUnlocked(row.RowId))
						{
							float value = ((float)item2.X - 1024f) * num;
							float value2 = ((float)item2.Y - 1024f) * num;
							list.Add((text, MapUtil.ConvertWorldCoordXZToMapCoord(value, mapRow.SizeFactor, mapRow.OffsetX), MapUtil.ConvertWorldCoordXZToMapCoord(value2, mapRow.SizeFactor, mapRow.OffsetY)));
						}
					}
				}
			}
		}
		catch (Exception exception)
		{
			log.Debug(exception, "[SrankFlag] 大水晶坐标读取失败");
		}
		return list;
	}

	private AetheryteHit? AetheryteForRoute(string map, List<Pt> pts)
	{
		try
		{
			if (!TryResolveZone(map, out uint _, out uint mapId, out string _))
			{
				return null;
			}
			Lumina.Excel.Sheets.Map mapRow = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>()?.GetRow(mapId) ?? default(Lumina.Excel.Sheets.Map);
			if (mapRow.RowId == 0)
			{
				return null;
			}
			AetheryteHit? result = null;
			foreach (var item in AetherytesOnMap(mapRow))
			{
				float num = float.MaxValue;
				foreach (Pt pt in pts)
				{
					num = MathF.Min(num, YalmsBetween((int)mapRow.SizeFactor, item.X, item.Y, pt.X, pt.Y));
				}
				if (!result.HasValue || (double)num < result.Value.Dist)
				{
					result = new AetheryteHit(item.Name, item.X, item.Y, num);
				}
			}
			return result;
		}
		catch
		{
			return null;
		}
	}

	private unsafe bool AetheryteUnlocked(uint aetheryteId)
	{
		try
		{
			UIState* ptr = UIState.Instance();
			if (ptr == null)
			{
				return false;
			}
			return ptr->IsAetheryteUnlocked(aetheryteId);
		}
		catch
		{
			return false;
		}
	}

	private bool AtForecasterLanding(uint mapId, float distance)
	{
		if (!clientState.IsLoggedIn || IsZoning() || clientState.MapId != mapId ||
			objectTable.LocalPlayer is not { } player || condition[ConditionFlag.Jumping]) return false;
		bool airborne = condition[ConditionFlag.InFlight];
		if (!airborne || distance > ForecasterArrival.Radius)
			return ForecasterArrival.CanDismount(distance, airborne, null);

		// flyflag descends to a point on the navigation mesh. X/Z alone also matches
		// a character flying over the flag, well above the end of that descent.
		Vector3? landing;
		try
		{
			var flag = pi.GetIpcSubscriber<Vector3?>("vnavmesh.Query.Mesh.FlagToPoint");
			landing = flag.HasFunction ? flag.InvokeFunc() : null;
		}
		catch (Exception) { return false; }
		if (landing is not { } target) return false;
		var offset = player.Position - target;
		float flagDistance = new Vector2(offset.X, offset.Z).Length();
		return ForecasterArrival.CanDismount(Math.Max(distance, flagDistance), true, offset.Y);
	}

	private void CastForecasterAtPoint(uint mapId, Pt point, System.Action next)
	{
		StopNav();
		DismountThen(() => WaitUntilOr(OnFootAtPoint, ChangeJob, Skip, 20, 200));

		bool OnFootAtPoint() => !Mounted() && !Mounting() && !condition[ConditionFlag.InFlight] &&
			AtForecasterLanding(mapId, YalmsTo(mapId, point.X, point.Y));
		void ChangeJob() => SwitchJobThen(JobBlueMage, "青魔法师", () =>
		{
			if (CurrentJobId() != 36 || !OnFootAtPoint()) { Skip(); return; }
			WaitUntilOr(SpellReady, Cast, Skip, 60, 250);
		});
		static unsafe bool SpellReady()
		{
			// Northerlies (BLU #52) can still be on recast after changing jobs.
			var actions = ActionManager.Instance();
			return actions != null && actions->GetActionStatus(ActionType.Action, 18297) == 0;
		}
		void Cast()
		{
			if (CurrentJobId() != 36 || !OnFootAtPoint()) { Skip(); return; }
			Print($"[天气预报机器人] 已在 {point.Id} 号点落地，施放狂风暴雪");
			Say(BluBlizzard);
			Sched(() => WaitUntilOr(() => !condition[ConditionFlag.Casting], next, next, 40, 250),
				TimeSpan.FromMilliseconds(800));
		}
		void Skip()
		{
			Print($"[天气预报机器人] {point.Id} 号点未能落稳或完成施法准备，跳过");
			next();
		}
	}

	private void WaitArrive(uint mapId, float x, float y, string label, System.Action then, System.Action giveUp)
	{
		int left = 1200;
		int still = 0;
		bool hasLast = false;
		Vector3 last = Vector3.Zero;
		int retries = 0;
		Sched(Tick, TimeSpan.FromMilliseconds(120L));
		void Tick()
		{
			float num = YalmsTo(mapId, x, y);
			bool flag = false;
			try
			{
				var localPlayer = objectTable.LocalPlayer;
				if (localPlayer != null)
				{
					Vector3 position = localPlayer.Position;
					if (hasLast && Vector3.Distance(position, last) < 0.4f)
					{
						still++;
					}
					else
					{
						still = 0;
					}
					last = position;
					hasLast = true;
					flag = true;
				}
			}
			catch
			{
			}
			if (StrictArriveHunts.Contains(label))
			{
				bool flag2 = !Mounted() && !condition[ConditionFlag.InFlight];
				if ((num <= 5f) & flag2)
				{
					Print($"[{label}] 已严格到达触发点（{num:F1} 亚尔，已落地），立即停寻路并自爆");
					StopNav();
					then();
				}
				else if (flag && still >= 20 && num <= 10f)
				{
					Print($"[{label}] 已落在触发点附近（{num:F1} 亚尔，落稳），容错放行自爆");
					StopNav();
					then();
				}
				else if (--left <= 0)
				{
					giveUp?.Invoke();
				}
				else
				{
					Sched(Tick, TimeSpan.FromMilliseconds(150L));
				}
			}
			else
			{
				if (flag && still >= 20)
				{
					if (label == ForecasterArrival.Hunt)
					{
						// A long path calculation or the final descent may briefly stand still.
						// Leave the current flyflag running until it finishes or the point times out.
						if (ForecasterPathBusy())
						{
							still = 0;
							if (--left <= 0) giveUp();
							else Sched(Tick, TimeSpan.FromMilliseconds(150));
							return;
						}
						if (AtForecasterLanding(mapId, num))
						{
							then();
							return;
						}
					}
					else if (num <= 12f)
					{
						Print($"已在点上停稳（{num:F0} 亚尔），动手");
						then();
						return;
					}
					else if (num <= 25f)
					{
						Print($"还差 {num:F0} 亚尔停稳——够近了，直接算到点");
						then();
						return;
					}
					still = 0;
					if (retries >= 2)
					{
						Print($"这个点没能飞到（还差 {num:F0} 亚尔），跳过");
						giveUp?.Invoke();
						return;
					}
					retries++;
					Print($"寻路卡住了（还差 {num:F0} 亚尔），继续飞，不下坐骑");
					Say("/vnav flyflag");
				}
				if (--left <= 0)
				{
					giveUp?.Invoke();
				}
				else
				{
					Sched(Tick, TimeSpan.FromMilliseconds(150L));
				}
			}
		}
	}

	private bool ForecasterPathBusy()
	{
		try
		{
			var planning = pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress");
			var moving = pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning");
			return (planning.HasFunction && planning.InvokeFunc()) || (moving.HasFunction && moving.InvokeFunc());
		}
		catch (Exception) { return false; }
	}

	private GotoResult GotoAetheryte(string map, string world, string huntCn = "", bool fromQueue = false)
	{
		BeginTravel(fromQueue);
		var destination = NearestAetheryte(map, 0f, 0f, huntCn);
		return TravelAndPrepare(destination, map, world, huntCn, expectedWorld =>
		{
			// Queue jobs have their own retry timer. Manual travel can only schedule
			// a discard after confirmed arrival, even if we started on the same map.
			if (!fromQueue && DiscardMaps.ContainsKey(map))
			{
				Sched(() =>
				{
					if (CanDiscardHere(expectedWorld, map)) Print(DiscardTrigger().Message);
					else Print("[前往] 目标服务器或地图已改变，取消丢弃");
				}, TimeSpan.FromMilliseconds(2500));
			}
			if (huntCn != "牛头黑神") return;
			int done = 0;
			Loop();
			void Loop()
			{
				if (fromQueue && done >= AutoBombTries)
				{
					autoRouteDoneAt = DateTime.UtcNow;
					Print($"[牛头黑神] 已自爆 {AutoBombTries} 次没出怪，先停手（概率触发，可以稍后重试）");
					return;
				}
				done++;
				SelfDestructThen(huntCn, "大水晶", map, Loop, Loop);
			}
		});
	}

	private bool WorldReady(string world)
	{
		if (string.IsNullOrWhiteSpace(world))
		{
			return true;
		}
		try
		{
			return !IsZoning() && objectTable.LocalPlayer != null && string.Equals(CurrentWorldName(), world, StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	private void DismountThen(System.Action then)
	{
		if (!Mounted())
		{
			then();
			return;
		}
		Say(DefaultMountCmd);
		int tries = 0;
		Sched(Tick, TimeSpan.FromMilliseconds(150L));
		void Tick()
		{
			if (!Mounted())
			{
				then();
			}
			else
			{
				tries++;
				if (tries == 6)
				{
					Say("/mount");
				}
				else if (tries == 12)
				{
					Say(DefaultMountCmd);
				}
				else if (tries >= 20)
				{
					Print("[坐骑] 下坐骑没成功，先继续（还骑着的话技能会因为坐骑状态放不出来）");
					then();
					return;
				}
				Sched(Tick, TimeSpan.FromMilliseconds(150L));
			}
		}
	}

	private bool Mounted()
	{
		try
		{
			return condition[ConditionFlag.Mounted] || condition[ConditionFlag.RidingPillion];
		}
		catch
		{
			return false;
		}
	}

	private bool Mounting()
	{
		try
		{
			return condition[ConditionFlag.Mounting] || condition[ConditionFlag.Mounting71] || condition[ConditionFlag.MountOrOrnamentTransition];
		}
		catch
		{
			return false;
		}
	}

	private bool CanMountNow()
	{
		try
		{
			if (Mounted() || Mounting())
			{
				return false;
			}
			if (condition[ConditionFlag.BetweenAreas])
			{
				return false;
			}
			if (condition[ConditionFlag.OccupiedInCutSceneEvent])
			{
				return false;
			}
			if (condition[ConditionFlag.WatchingCutscene])
			{
				return false;
			}
			if (condition[ConditionFlag.InCombat])
			{
				return false;
			}
			return true;
		}
		catch
		{
			return true;
		}
	}

	private void MountUpThen(System.Action then)
	{
		if (Mounted())
		{
			then();
			return;
		}
		int elapsed = 0;
		int nextSend = 0;
		int sent = 0;
		Sched(Tick, TimeSpan.FromMilliseconds(200));
		void Tick()
		{
			if (Mounted())
			{
				Print("[坐骑] 已上坐骑，继续寻路");
				Sched(then, TimeSpan.FromMilliseconds(500));
				return;
			}
			if (elapsed >= 12000)
			{
				Print("[坐骑] 12 秒没召唤成功（采集硬直 / 副本 / 剧情 / 战斗中都骑不上），改用 /vnav moveflag 地面寻路");
				then();
				return;
			}
			if (elapsed >= nextSend && CanMountNow())
			{
				sent++;
				string text = sent < 3 ? DefaultMountCmd : FallbackMountCmd;
				Say(text);
				Print(sent == 1 ? "[坐骑] " + text : $"[坐骑] 还没骑上，重试第 {sent} 次（{text}）");
				nextSend = elapsed + 3500;
			}
			elapsed += 300;
			Sched(Tick, TimeSpan.FromMilliseconds(300));
		}
	}

	private bool InMap(string map)
	{
		try
		{
			if (condition[ConditionFlag.BetweenAreas])
			{
				return false;
			}
			return Normalize(TerritoryName(clientState.TerritoryType)) == Normalize(map);
		}
		catch
		{
			return false;
		}
	}

	private FlagResult TeleportNearest(string map, float x, float y)
	{
		BeginTravel();
		AetheryteHit? aetheryteHit = NearestAetheryte(map, x, y);
		if (aetheryteHit.HasValue)
		{
			AetheryteHit valueOrDefault = aetheryteHit.GetValueOrDefault();
			bool accepted=TryNativeTeleport(valueOrDefault,out string reason);
			return new FlagResult(accepted,accepted?"已发起原生传送："+valueOrDefault.Name:reason);
		}
		return new FlagResult(Ok: false, "在「" + map + "」找不到大水晶");
	}

	private FlagResult WorldTravel(string world)
	{
		if (string.IsNullOrWhiteSpace(world))
		{
			return new FlagResult(Ok: false, "服务器名不能为空");
		}
		if (string.Equals(CurrentWorldName(), world, StringComparison.OrdinalIgnoreCase))
		{
			return new FlagResult(Ok: true, "已经在 " + world + "，无需跨服");
		}
		Resume();
		SendWorldTravel(world);
		return new FlagResult(Ok: true, "已发送跨服传送：" + world);
	}

	private void SendWorldTravel(string world)
	{
		if (!string.IsNullOrWhiteSpace(world))
		{
			Say("/pdr worldtravel " + world);
		}
	}

	private FlagResult ChangeInstance(int line)
	{
		if (line <= 0)
		{
			return new FlagResult(Ok: false, "分线编号要 > 0");
		}
		Resume();
		Say("/pdr insc " + line);
		return new FlagResult(Ok: true, "已发送切分线：" + line + " 线");
	}

	private AetheryteHit? NearestAetheryte(string mapName, float x, float y, string huntCn = "")
	{
		ExcelSheet<Lumina.Excel.Sheets.Map> excelSheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Map>();
		if (excelSheet == null)
		{
			return null;
		}
		string normalizedMap = Normalize(mapName);
		uint num = 0u;
		foreach (Lumina.Excel.Sheets.Map item in excelSheet)
		{
			if (Normalize(SafeMapName(item)) == normalizedMap)
			{
				num = item.RowId;
				break;
			}
		}
		if (num == 0)
		{
			return null;
		}
		ExcelSheet<Lumina.Excel.Sheets.Aetheryte> excelSheet2 = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>();
		if (excelSheet2 == null)
		{
			return null;
		}
		HuntAetheryte.TryGetValue(huntCn, out var text);
		string[] array = ((text == null) ? Array.Empty<string>() : (from text3 in text.Split('|').Select(Normalize)
			where text3.Length > 0
			select text3).ToArray());
		AetheryteHit? result = null;
		foreach (Lumina.Excel.Sheets.Aetheryte item2 in excelSheet2)
		{
			if (item2.Map.RowId != num || !item2.IsAetheryte || !AetheryteUnlocked(item2.RowId))
			{
				continue;
			}
			string text2 = SafePlaceNameFrom(item2);
			if (!string.IsNullOrEmpty(text2))
			{
				AetheryteHit aetheryteHit = new AetheryteHit(text2, x, y, 0.0, item2.RowId, item2.Territory.RowId);
				if (array.Length == 0)
				{
					return aetheryteHit;
				}
				string n = Normalize(text2);
				if (array.Any((string w) => n.Contains(w, StringComparison.Ordinal)))
				{
					return aetheryteHit;
				}
				result ??= aetheryteHit;
			}
		}
		return result;
	}

	private FlagResult NavTo(string mapName, float x, float y, string world = "", string huntCn = "")
	{
		FlagResult result = Flag(mapName, x, y);
		if (!result.Ok)
		{
			return result;
		}
		BeginTravel();
		bool flag = false;
		if (!string.IsNullOrWhiteSpace(world))
		{
			if (!string.Equals(CurrentWorldName(), world, StringComparison.OrdinalIgnoreCase))
			{
				SendWorldTravel(world);
				flag = true;
				Print("跨服目标 " + world + "，落地后自动寻路。");
			}
			else
			{
				Print("已在 " + world + "，无需跨服。");
			}
		}
		if (flag)
		{
			WaitUntilOr(() => WorldReady(world), StartNav, () => AbortTravel("跨服超时，未到达 " + world), 240);
		}
		else
		{
			Sched(StartNav, TimeSpan.FromMilliseconds(1200L));
		}
		return new FlagResult(Ok: true, result.Message + "，" + (flag ? "跨服落地后" : "马上") + "上坐骑 + 自动飞行寻路（/vnav flyflag）", result.TerritoryId, result.MapId);
		void StartNav()
		{
			RunPrepAtDestination(huntCn, world, mapName, () =>
			{
				FlyFlagThen(() =>
				{
				});
			});
		}
	}

	private void StopNav()
	{
		Say("/vnav stop");
	}

	private bool VnavReady()
	{
		try
		{
			return pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc();
		}
		catch
		{
			return true;
		}
	}

	private float VnavBuildProgress()
	{
		try
		{
			return pi.GetIpcSubscriber<float>("vnavmesh.Nav.BuildProgress").InvokeFunc();
		}
		catch
		{
			return 1f;
		}
	}

	private void WaitNavReadyThen(System.Action then, double timeoutSec = 120.0)
	{
		DateTime start = DateTime.UtcNow;
		Poll();
		void Poll()
		{
			if (VnavReady())
			{
				then();
			}
			else
			{
				double totalSeconds = (DateTime.UtcNow - start).TotalSeconds;
				if (totalSeconds >= timeoutSec)
				{
					Print("[寻路] 等 vnavmesh 加载超过 " + (int)timeoutSec + " 秒仍未就绪，仍尝试寻路（若一直不动请手动 /vnav reload）");
					then();
				}
				else
				{
					if ((int)totalSeconds % 5 == 0)
					{
						float num = VnavBuildProgress();
						Print("[寻路] 等待 vnavmesh 加载当前地图寻路网格…（" + ((num > 0f) ? ((num * 100f).ToString("F0") + "%") : "加载中") + "）");
					}
					Sched(Poll, TimeSpan.FromSeconds(1));
				}
			}
		}
	}

	private void FlyFlagThen(System.Action after)
	{
		WaitNavReadyThen(() =>
		{
			MountUpThen(() =>
			{
				if (Mounted())
				{
					Say("/vnav flyflag");
				}
				else
				{
					Print("[寻路] 没坐骑，改用地面寻路 /vnav moveflag");
					Say("/vnav moveflag");
				}
				after();
			});
		});
	}

	private void MainPrimary(string en, string world)
	{
		var snapshotData = worldCenters.GetValueOrDefault(world);
		if (snapshotData == null)
		{
			return;
		}
		var h = snapshotData.hunts.FirstOrDefault((HuntData x) => x.en == en);
		if (h == null)
		{
			return;
		}
		if (IsTriggered(en, world))
		{
			Print($"[{h.cn}] 已被他人触发（{world}），不再前往。击杀播报或主站击杀时间到了才会解锁。");
			nativeHud?.ForceMainRefresh();
			return;
		}
		List<Pt> list = GreensFor(h, world, out var pointScope, out _, request: true);
		if (h.cn == "顾尼图")
		{
			GounituTrigger(world);
			Print("[" + h.cn + "] 开始自动触发（切战士 → 传黑风海 → 飞触发点 → 水蛭飞斧 → 挑衅冰海天使）");
			return;
		}
		if (list.Count > 0)
		{
			Pt pt = list[0];
			GotoResult gotoResult = Goto(h.map, pt.X, pt.Y, world, (int)(pointScope?.Instance ?? 0), h.cn, nav: true, list);
			Print("[" + h.cn + "] " + gotoResult.Message);
			return;
		}
		GotoResult gotoResult2 = GotoAetheryte(h.map, world, h.cn);
		Print("[" + h.cn + "] " + gotoResult2.Message);
	}

	private List<Pt> GreensFor(HuntData hunt, string world, out SpawnLocation? scope, out string source, bool request = false)
	{
		scope = null;
		source = "";
		if (!PointHunts.Contains(hunt.cn) || NoPointHunts.Contains(hunt.cn) || hunt.cn == "顾尼图") return [];
		scope = PreferredPointScope(hunt, world);
		if (scope is not { } location) return [];
		if (request) RequestPointMapData(location, hunt, false);
		var points = ResolveHuntMapPoints(location, hunt, DateTimeOffset.UtcNow, out var origin);
		if (origin == "静态候选点") return [];
		source = origin;
		return points.Where(point => point.Kind == SpawnPointKind.Remaining)
			.Select(point => new Pt(point.Id, point.X, point.Y, 'g')).ToList();
	}

	private void MainFlagPoint(string en, string world, uint instance, float x, float y)
	{
		if (worldCenters.GetValueOrDefault(world)?.hunts.FirstOrDefault(hunt => hunt.en == en) is not { } hunt) return;
		var route = GreensFor(hunt, world, out var scope, out _, request: true);
		if (scope?.Instance != instance || !route.Any(point => Math.Abs(point.X - x) < 0.001f && Math.Abs(point.Y - y) < 0.001f))
		{
			Print("排点或线路已更新，请重新选择坐标。");
			return;
		}
		var result = Flag(hunt.map, x, y);
		if (!result.Ok) Print(result.Message);
	}

	private void Sched(System.Action act, TimeSpan delay) => travelSchedule.Schedule(act, delay);

	private void CancelTravel()
	{
		travelSchedule.Stop();
		preparationLocationGuard = null;
		travelPreparationPending = false;
		ReleaseGathering();
		if (ownsArtisanCraft)
		{
			ownsArtisanCraft = false;
			ArtisanSetEndurance(false);
		}
	}

	private void EndTravelSession()
	{
		// Logout and unload must invalidate callbacks without sending commands to the client.
		CancelTravel();
		ResetAutoRun();
		autoQueue.Clear();
		autoHits.Clear();
		autoSkipped.Clear();
		autoIdx = autoTotal = 0;
		autoCurrent = "";
		autoStatus = "未开始：勾选服务器和 S 后点「开始自动前往」";
	}

	private void StopAll(bool quiet = false)
	{
		CancelTravel();
		if (!quiet)
		{
			ResetAutoRun();
			autoStatus = "已停止";
		}
		Say("/vnav stop", force: true);
		if (quiet)
		{
			return;
		}
		string text = "";
		try
		{
			if (condition[ConditionFlag.Casting])
			{
				text = "；正在读条的这一下会照常放出来（读条打断不了），之后不会再有任何动作";
			}
			else if (condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BetweenAreas])
			{
				text = "；当前还在副本里，DailyRoutines 的进退副本会自己把这一轮走完，走完后就不会再动了";
			}
			else if (Dead())
			{
				text = "；你已经倒地，返回大水晶的弹窗留给你自己点";
			}
		}
		catch
		{
		}
		Print("已停止全部工作：路线、上坐骑、到点动作、进退副本都已取消" + text);
	}

	private void Resume() => travelSchedule.Resume();
}
