using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;

namespace SrankFlag;

public sealed partial class Plugin
{
	private sealed record AutoJob(string World, string HuntCn, string HuntEn, string Map);

	private bool autoRunOpen;

	private bool autoHudOpen;

	private bool autoPaused;

	private string autoPauseReason = "";

	private int autoStyle = 1;

	private bool autoOnlyOpen = true;

	private bool autoAllWorlds = true;

	private readonly HashSet<string> autoWorlds = new HashSet<string>(StringComparer.Ordinal);

	private readonly HashSet<string> autoHunts = new HashSet<string>(StringComparer.Ordinal);

	private int autoNativePage;

	private static readonly string[] AutoMapNames = new string[11]
	{
		"克扎玛乌卡湿地", "亚克特尔树海", "遗产之地", "活着的记忆", "厄尔庇斯", "加雷马", "迷津", "安穆·艾兰", "雷克兰德", "珂露西亚岛",
		"黑风海"
	};

	private static readonly HashSet<string> AutoMaps = new HashSet<string>(AutoMapNames, StringComparer.Ordinal);

	private readonly List<AutoJob> autoQueue = new List<AutoJob>();

	private int autoIdx;

	private bool autoRunning;

	private int RemainingJobs => Math.Max(0, autoQueue.Count - autoIdx);

	private int autoToken;

	private DateTime autoJobStart;

	private string autoStatus = "未开始：勾选服务器和 S 后点「开始自动前往」";

	private string autoCurrent = "";

	private string autoHit = "";

	private (uint MapId, Pt Point)? autoRouteTarget;

	private int autoTotal;

	private DateTime autoGatherDoneAt;

	private long autoWaitBeganAt;

	private DateTime autoRouteDoneAt;

	private int autoPointCount;

	private DateTime autoDiscardDoneAt;

	private DateTime autoLastLogAt;

	private bool autoRouteStarted;

	private bool autoPrepFailed;

	private DateTime autoTravelAt;


	private const int AutoDiscardRetries = 2;

	private const double AutoCrossFailSeconds = 90.0;

	private const double AutoTeleFailSeconds = 90.0;

	private const int TriggerGraceSeconds = 5;

	private AutoJob? autoJob;

	private long autoTriggerCheckAt;

	private readonly List<(string world, string cn)> autoHits = new List<(string, string)>();

	private readonly List<(string cn, string kind, string detail)> autoSkipped = new List<(string, string, string)>();

	private static readonly HashSet<string> QuickActionHunts = new HashSet<string>(StringComparer.Ordinal) { "多智兽", "阿姆斯特朗", "天气预报机器人" };

	private const int AutoBombTries = 4;

	private static bool AutoMapOk(HuntData x)
	{
		return AutoMaps.Contains(x.map);
	}

	private void OnChatMessage(IHandleableChatMessage msg)
	{
		try
		{
			string message = msg.Message.TextValue;
			if (string.IsNullOrEmpty(message) || !message.Contains("感受到了") ||
				(!message.Contains("气息") && !message.Contains("恶名"))) return;
			if (!autoRunning)
			{
				autoHit = message.Trim();
				return;
			}

			// Deduplicate within this job. A global time window could block a new
			// job's only notification and leave its monitor waiting indefinitely.
			if (autoHit.Length > 0 || autoJob is not { } job || !WorldReady(job.World) || !InMap(job.Map)) return;
			autoHit = message.Trim();
			int token = autoToken;
			Sched(() =>
			{
				if (token == autoToken && autoRunning && autoHit.Length > 0) AutoHandleHit(job);
			}, TimeSpan.Zero);
		}
		catch (Exception error)
		{
			log.Warning(error, "[SrankFlag] 处理触发消息失败");
		}
	}

	private void AutoHandleHit(AutoJob job)
	{
		string name = job.World + " · " + job.HuntCn;
		if (!autoHits.Contains((job.World, job.HuntCn))) autoHits.Add((job.World, job.HuntCn));
		Print("✅ [自动前往] 检测到「" + autoHit + "」");
		Print("✅ " + name + " 触发成功！");

		int skipped = 0;
		for (int i = autoQueue.Count - 1; i >= autoIdx; i--)
		{
			if (autoQueue[i].HuntCn != job.HuntCn) continue;
			autoQueue.RemoveAt(i);
			skipped++;
		}
		if (skipped > 0) Print($"[自动前往] 剩下 {skipped} 个「{job.HuntCn}」的其它服任务跳过（已经触发到了）");
		autoHit = "";
		AutoPause("✅ " + name + " 触发成功");
	}

	private void AutoStart()
	{
		var data = srankData?.data;
		if (data == null)
		{
			Print("[自动前往] 数据还没加载好，稍后再试");
			return;
		}
		var hunts = data.hunts.Where(h => !Visibility.IsHidden(h.en) && autoHunts.Contains(h.cn) && AutoMapOk(h)).ToList();
		string currentWorld = CurrentWorldName();
		var worlds = data.worlds.Where(w => w.Length > 0 && (autoAllWorlds || autoWorlds.Contains(w)))
			.Distinct(StringComparer.Ordinal)
			.OrderByDescending(w => string.Equals(w, currentWorld, StringComparison.OrdinalIgnoreCase)).ToList();
		if (hunts.Count == 0 || worlds.Count == 0)
		{
			Print("[自动前往] 请至少勾选一个服务器和一只 S");
			return;
		}

		Print("[自动前往] 启用前请确认已开启以下插件：");
		Print("  · vnavmesh-cn（寻路 / flyflag / movetarget）— " + (VnavReady() ? "已检测到 ✓" : "未检测到 ✗ 请先启用"));
		Print("  · DailyRoutines · 跨界传送模块（跨服依赖 /pdr worldtravel）");
		Print("  · GatherBuddyReborn（采集类 S 需要：采集清单里配好矮人棉、数量 999）");
		if (autoRunning) StopAll(quiet: true);
		ResetAutoRun();
		autoQueue.Clear();
		autoSkipped.Clear();
		autoHits.Clear();
		autoCurrent = "";
		autoIdx = 0;

		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		var byWorld = worlds.ToDictionary(w => w, _ => new List<AutoJob>(), StringComparer.Ordinal);
		foreach (var hunt in hunts)
		{
			if (ConditionForecast.HasSpec(hunt.en) && ConditionForecast.NextWindow(hunt.en, now) is { } window &&
				!(window.Start <= now && now < window.End))
			{
				autoSkipped.Add((hunt.cn, "条件窗口没到", ConditionForecast.LabelOf(hunt.en) + "｜" + ConditionForecast.Describe(hunt.en, now)));
				continue;
			}

			bool eligible = false;
			bool triggered = false;
			foreach (string world in worlds)
			{
				if (autoOnlyOpen && !IsOpenAt(hunt, world, now)) continue;
				eligible = true;
				if (IsTriggered(hunt.en, world)) triggered = true;
				else byWorld[world].Add(new AutoJob(world, hunt.cn, hunt.en, hunt.map));
			}
			if (!eligible) autoSkipped.Add((hunt.cn, "没进闸", ""));
			if (triggered) autoSkipped.Add((hunt.cn, "已被触发", "聊天栏/主站已报这只 S，跳过"));
		}

		var order = new List<string>();
		foreach (string world in worlds)
		{
			var jobs = byWorld[world];
			if (jobs.Count == 0) continue;
			autoQueue.AddRange(jobs);
			order.Add($"{world}({jobs.Count})");
		}
		autoTotal = autoQueue.Count;
		if (autoTotal == 0)
		{
			Print("[自动前往] 勾选的 S 一个都去不了：");
			PrintSkipReport(detail: true);
			autoStatus = "没有可去的 S（原因见聊天框）";
			return;
		}
		Print($"[自动前往] 出发：{autoTotal} 个任务" + (autoSkipped.Count > 0 ? $"，另有 {autoSkipped.Count} 只跳过（收工汇总）" : ""));
		Print("[自动前往] 顺序：" + string.Join(" → ", order.Take(6)) + (order.Count > 6 ? $" → …共 {order.Count} 个服" : ""));
		autoRunning = true;
		autoStatus = "准备出发…";
		AutoStep();
	}

	private void PrintSkipReport(bool detail)
	{
		if (autoSkipped.Count == 0)
		{
			return;
		}
		List<IGrouping<string, (string, string, string)>> list = (from s in autoSkipped
			group s by s.kind).ToList();
		if (!detail)
		{
			IEnumerable<string> values = list.Select((IGrouping<string, (string cn, string kind, string detail)> g) => $"{g.Key} {g.Select(((string cn, string kind, string detail) x) => x.cn).Distinct().Count()}");
			Print($"[自动前往] 没跑成 {DistinctSkipped()} 只：{string.Join(" · ", values)}");
			return;
		}
		Print($"[自动前往] 本次没跑成的 {DistinctSkipped()} 只：");
		foreach (IGrouping<string, (string, string, string)> item in list)
		{
			IEnumerable<string> values2 = item.GroupBy(((string cn, string kind, string detail) s) => s.cn).Select((IGrouping<string, (string cn, string kind, string detail)> n) =>
			{
				string? text = n.Select(x => x.detail).FirstOrDefault(x => x.Length > 0);
				return (text == null || text.Length <= 0) ? n.Key : (n.Key + "（" + text + "）");
			});
			Print("  · " + item.Key + "：" + string.Join("、", values2));
		}
	}

	private int DistinctSkipped()
	{
		return autoSkipped.Select(((string cn, string kind, string detail) s) => s.cn).Distinct().Count();
	}

	private bool IsOpenAt(HuntData h, string world, long now)
	{
		WorldDeath[] worlds = h.worlds;
		foreach (WorldDeath worldDeath in worlds)
		{
			if (string.Equals(worldDeath.world, world, StringComparison.Ordinal))
			{
				return CalcState(h, worldDeath, now).State == "open";
			}
		}
		return false;
	}

	private List<string> OpenWorldsOf(HuntData h, long now)
	{
		List<string> list = new List<string>();
		WorldDeath[] worlds = h.worlds;
		foreach (WorldDeath worldDeath in worlds)
		{
			if (CalcState(h, worldDeath, now).State == "open")
			{
				list.Add(worldDeath.world);
			}
		}
		return list;
	}

	private static string WorldsHint(List<string> ws)
	{
		if (ws.Count == 0)
		{
			return "";
		}
		if (ws.Count <= 2)
		{
			return string.Join("、", ws);
		}
		return $"{ws[0]} +{ws.Count - 1}";
	}

	private void AutoStep()
	{
		if (!autoRunning)
		{
			return;
		}
		while (autoIdx < autoQueue.Count)
		{
			AutoJob autoJob = autoQueue[autoIdx];
			bool hidden = Visibility.IsHidden(autoJob.HuntEn);
			if (!hidden && !IsTriggered(autoJob.HuntEn, autoJob.World)) break;
			autoIdx++;
			autoSkipped.Add((autoJob.HuntCn, hidden ? "手动隐藏" : "已被触发", hidden ? "该种类已隐藏" : "出发前发现已被他人触发（" + autoJob.World + "）"));
			Print($"[自动前往] {autoJob.World} · {autoJob.HuntCn} {(hidden ? "已隐藏" : "已触发")}，跳过（不出门）");
		}
		if (autoIdx >= autoQueue.Count)
		{
			AutoFinish();
			return;
		}
		AutoJob job = autoQueue[autoIdx++];
		this.autoJob = job;
		autoHit = "";
		autoCurrent = job.World + " · " + job.HuntCn;
		autoStatus = $"前往 {autoCurrent}（{autoIdx}/{autoTotal}）";
		autoRouteTarget = null;
		Print($"[自动前往] ({autoIdx}/{autoTotal}) {job.World} · {job.HuntCn}（{job.Map}）");
		autoToken++;
		gounituFinishedAt = default;
		gounituFlowOk = false;
		gounituStartedAt = default;
		autoWaitBeganAt = default;
		autoGatherDoneAt = default;
		autoRouteDoneAt = default;
		autoRouteStarted = false;
		autoPrepFailed = false;
		autoDiscardDoneAt = default;
		autoLastLogAt = default;
		autoTravelAt = default;
		StopAll(quiet: true);
		uint line = (uint)Math.Max(0, HuntLineOverride(job.HuntEn, job.World));
		List<Pt> greens = new List<Pt>();
		if (job.HuntCn == "顾尼图")
		{
			greens.Add(GounituPt);
		}
		else if (srankData?.data?.hunts.FirstOrDefault(hunt => hunt.en == job.HuntEn) is { } hunt)
		{
			greens = GreensFor(hunt, job.World, out var scope, out _, request: true);
			line = scope?.Instance ?? line;
		}
		string text = AutoTriggerHint(job.HuntCn, job.Map);
		if (text.Length > 0)
		{
			Print("[自动前往] " + job.HuntCn + " 的触发方式：" + text);
		}
		Plugin plugin = this;
		string text2 = $"[自动前往] {job.HuntCn} 取到 {greens.Count} 个触发点";
		string text3;
		if (greens.Count != 0)
		{
			text3 = ((greens.Count > 1) ? "（会一个一个接着试，直到刷出来或全部试完）" : "");
		}
		else
		{
			text3 = "（没有点位，只传大水晶，不会做点位动作）";
		}
		plugin.Print(text2 + text3);
		if (AutoInCombat())
		{
			Resume();
			Print("[自动前往] 还在战斗状态，先等脱战再出发（最多 20 秒）");
			WaitUntilOr(() => !AutoInCombat(), () =>
			{
				AutoDepart(job, greens, line);
			}, () =>
			{
				AutoDepart(job, greens, line);
			}, 40);
		}
		else
		{
			AutoDepart(job, greens, line);
		}
	}

	private void AutoDepart(AutoJob job, List<Pt> greens, uint line)
	{
		try
		{
			if (job.HuntCn != "顾尼图" && srankData?.data?.hunts.FirstOrDefault(hunt => hunt.en == job.HuntEn) is { } currentHunt)
			{
				greens = GreensFor(currentHunt, job.World, out var scope, out _);
				line = scope?.Instance ?? line;
			}
			autoPointCount = greens.Count;
			if (greens.Count > 0)
			{
				Pt pt = greens[0];
				GotoResult gotoResult = Goto(job.Map, pt.X, pt.Y, job.World, (int)line, job.HuntCn, nav: true, greens, fromQueue: true);
				if (!gotoResult.Ok)
				{
					AbortTravel(gotoResult.Message);
					return;
				}
			}
			else
			{
				GotoResult gotoResult2 = GotoAetheryte(job.Map, job.World, job.HuntCn, fromQueue: true);
				if (!gotoResult2.Ok)
				{
					AbortTravel(gotoResult2.Message);
					return;
				}
			}
		}
		catch (Exception ex)
		{
			AbortTravel("出发出错：" + ex.Message);
			return;
		}
		autoJobStart = DateTime.UtcNow;
		autoLastLogAt = autoJobStart;
		AutoMonitor(job, greens);
	}

	private bool AutoInCombat()
	{
		try
		{
			return condition[ConditionFlag.InCombat];
		}
		catch
		{
			return false;
		}
	}

	private void AutoMonitor(AutoJob job, List<Pt> greens)
	{
		int token = autoToken;
		Sched(() =>
		{
			if (token != autoToken || !autoRunning || autoHit.Length > 0 || AutoPrepFailedStep(job)) return;
			if (travelPreparationPending)
			{
				autoStatus = $"{job.World} · {job.HuntCn} 等待落地及触发准备";
				AutoMonitor(job, greens);
				return;
			}

			// Crossing, teleporting and preparation each have their own timeout.
			// Start the route budget only once they have all completed.
			DateTime now = DateTime.UtcNow;
			if (autoTravelAt == default) autoTravelAt = now;
			double elapsed = (now - autoTravelAt).TotalSeconds;
			bool worldReady = WorldReady(job.World);
			if (!worldReady || !InMap(job.Map))
			{
				string stage = worldReady ? "传送" : "跨服";
				double limit = worldReady ? AutoTeleFailSeconds : AutoCrossFailSeconds;
				if (elapsed >= limit)
				{
					Print($"[自动前往] {autoCurrent} {stage} {limit:F0} 秒没成功，跳过这只" + (worldReady ? "" : "（请确认 DailyRoutines 的「跨界传送指令」模块已启用）"));
					autoSkipped.Add((job.HuntCn, stage + "失败", $"{stage} {limit:F0} 秒没成功（{job.World}）"));
					AutoStep();
					return;
				}
				autoStatus = $"{autoCurrent} {stage}中（{(worldReady ? job.Map : job.World)}，{elapsed:F0}s）";
			}
			else
			{
				AutoMaybeRetryRoute(job, greens);
				// StartGreenRoute selects the nearest point, not necessarily greens[0].
				float distance = autoRouteTarget is { } target
					? YalmsTo(target.MapId, target.Point.X, target.Point.Y) : float.MaxValue;
				if (greens.Count == 0 || distance <= 40f || autoRouteDoneAt != default)
				{
					AutoBeginWait(job, token);
					return;
				}
				if (elapsed >= 300)
				{
					Print($"[自动前往] {autoCurrent} 300 秒没到点，跳过");
					autoSkipped.Add((job.HuntCn, "没飞到点", $"300 秒没到（{job.World}）"));
					AutoStep();
					return;
				}
				autoStatus = distance < float.MaxValue ? $"{autoCurrent} 飞行中（还差 {distance:F0} 亚尔）" : $"{autoCurrent} 在图上，定位中…";
			}
			if ((now - autoLastLogAt).TotalSeconds >= 30)
			{
				autoLastLogAt = now;
				Print($"[自动前往] {autoStatus}（{autoIdx}/{autoTotal}）");
			}
			AutoMonitor(job, greens);
		}, TimeSpan.FromSeconds(3));
	}

	private bool AutoPrepFailedStep(AutoJob job)
	{
		if (!autoPrepFailed)
		{
			return false;
		}
		autoPrepFailed = false;
		Print($"[自动前往] {job.World} · {job.HuntCn} 切换职业失败，判定触发失败，去下一只");
		autoSkipped.Add((job.HuntCn, "换装失败", "切职业没成功（" + job.World + "）"));
		AutoStep();
		return true;
	}

	private void AutoMaybeRetryRoute(AutoJob job, List<Pt> greens)
	{
		if (autoRouteStarted || greens.Count == 0 || !QuickActionHunts.Contains(job.HuntCn) ||
			(DateTime.UtcNow - autoTravelAt).TotalSeconds < 30 || !AtTravelDestination(job.World, job.Map) || !VnavReady()) return;
		Print($"[自动前往] {autoCurrent} 落地 30 秒还没开始巡点，重新排一次点位动作");
		StartGreenRoute(job.Map, greens, job.HuntCn);
	}

	private void AutoBeginWait(AutoJob job, int token)
	{
		if (token != autoToken)
		{
			return;
		}
		autoWaitBeganAt = System.Diagnostics.Stopwatch.GetTimestamp();
		bool flag = DiscardMaps.ContainsKey(job.Map);
		if (flag)
		{
			Print("[自动前往] " + job.HuntCn + " 的触发要「丢道具」，落地 3 秒后自动丢");
		}
		autoStatus = (flag ? (job.World + " · " + job.HuntCn + " 已到图，丢弃中…") : (job.World + " · " + job.HuntCn + " 已到点，等触发…"));
		if (flag)
		{
			Sched(() =>
			{
				AutoDiscard(job, token);
			}, TimeSpan.FromSeconds(3L));
		}
		AutoWaitTrigger(job, AutoWaitSeconds(job.HuntCn), token);
	}

	private bool AutoGounituTick(AutoJob job, int left)
	{
		if (gounituFinishedAt != default(DateTime))
		{
			double totalSeconds = (DateTime.UtcNow - gounituFinishedAt).TotalSeconds;
			if (totalSeconds < 20.0)
			{
				autoStatus = $"{job.World} · {job.HuntCn} 流程已走完，等刷新提示（{20 - (int)totalSeconds}s）";
				return false;
			}
			Print($"[自动前往] {job.World} · {job.HuntCn} 触发流程走完，{totalSeconds:F0} 秒没出刷新提示，下一只");
			autoSkipped.Add((job.HuntCn, "没触发出来", (gounituFlowOk ? "判到受击但没出怪" : "流程超时") + "（" + job.World + "）"));
			AutoStep();
			return true;
		}
		if (gounituStartedAt == default && System.Diagnostics.Stopwatch.GetElapsedTime(autoWaitBeganAt).TotalSeconds >= 60)
		{
			Print($"[自动前往] {job.World} · {job.HuntCn} 已到点 60 秒，触发流程还没起来" + "（多半卡在过图 / 下坐骑 / 没走到固定点），下一只");
			autoSkipped.Add((job.HuntCn, "没触发出来", "到点 60 秒流程未启动（" + job.World + "）"));
			AutoStep();
			return true;
		}
		autoStatus = ((gounituStartedAt == default(DateTime)) ? (job.World + " · " + job.HuntCn + " 已到点，等落地开始触发…") : $"{job.World} · {job.HuntCn} 触发流程进行中…（兜底 {left}s）");
		return false;
	}

	private int AutoWaitSeconds(string huntCn) => huntCn switch
	{
		"顾尼图" => 300,
		"多智兽" or "阿姆斯特朗" => 480 + Math.Max(0, autoPointCount - 1) * 90,
		"牛头黑神" => 480,
		"先驱勇士 阿提卡斯" => 200,
		ForecasterArrival.Hunt => 90,
		"得到宽恕的炫学" => 1900,
		_ => 100
	};

	private static string AutoTriggerHint(string huntCn, string map)
	{
		switch (huntCn)
		{
		case "顾尼图":
			return "飞到固定点 (29.8, 3.9) → 诱钓 3 只深海水蛭 → 挑衅冰海天使 → 等巨大化/最大化/口锥";
		case "多智兽":
		case "阿姆斯特朗":
			return "到绿点下坐骑 → 即刻咏唱 + 自爆（阿姆斯特朗要先穿帝国套）";
		case "牛头黑神":
			return $"传大水晶后自爆，最多 {AutoBombTries} 次";
		case "天气预报机器人":
			return "骑行至绿点落稳 → 下坐骑、切青魔法师 → 施放狂风暴雪";
		case "先驱勇士 阿提卡斯":
			return "落地切烹调师 → Artisan 做 HQ 犎牛牛排";
		case "得到宽恕的炫学":
			return "落地切园艺工 → 调用 GatherBuddy Reborn 自动采矮人棉（最多 300 次 / 触发即停；清单需配矮人棉×999）";
		default:
			return DiscardMaps.ContainsKey(map) ? "到图自动丢一组触发道具" : "";
		}
	}

	private static string AutoTriggerShort(string huntCn, string map)
	{
		switch (huntCn)
		{
		case "顾尼图":
			return "自动诱钓挑衅";
		case "多智兽":
		case "阿姆斯特朗":
			return "自动自爆";
		case "牛头黑神":
			return $"自爆×{AutoBombTries}";
		case "天气预报机器人":
			return "自动狂风暴雪";
		case "先驱勇士 阿提卡斯":
			return "自动做 HQ 牛排";
		case "得到宽恕的炫学":
			return "GBR 自动采矮人棉";
		default:
			return DiscardMaps.ContainsKey(map) ? "自动丢道具" : "";
		}
	}

	private void AutoDiscard(AutoJob job, int token, int tries = 0)
	{
		if (token != autoToken || !autoRunning || autoHit.Length > 0 || autoDiscardDoneAt != default)
		{
			return;
		}
		if (!CanDiscardHere(job.World, job.Map))
		{
			if (tries < AutoDiscardRetries)
			{
				Sched(() =>
				{
					AutoDiscard(job, token, tries + 1);
				}, TimeSpan.FromSeconds(4L));
			}
		}
		else if (DiscardTrigger().Ok)
		{
			autoDiscardDoneAt = DateTime.UtcNow;
		}
		else if (tries < AutoDiscardRetries)
		{
			Sched(() =>
			{
				AutoDiscard(job, token, tries + 1);
			}, TimeSpan.FromSeconds(5L));
		}
	}

	private bool AutoActionsDone(out double since, out string what)
	{
		since = 0.0;
		what = "";
		bool num = autoDiscardDoneAt != default(DateTime) && autoDiscardDoneAt >= autoJobStart;
		bool flag = autoGatherDoneAt != default(DateTime) && autoGatherDoneAt >= autoJobStart;
		DateTime dateTime = default;
		if (num)
		{
			dateTime = autoDiscardDoneAt;
			what = "丢弃完成";
		}
		if (flag && (dateTime == default(DateTime) || autoGatherDoneAt > dateTime))
		{
			dateTime = autoGatherDoneAt;
			what = "采集完成";
		}
		if (dateTime == default(DateTime))
		{
			if (autoRouteDoneAt == default(DateTime) || autoRouteDoneAt < autoJobStart)
			{
				return false;
			}
			dateTime = autoRouteDoneAt;
			what = autoPointCount > 0 ? "绿点走完" : "触发动作做完";
		}
		since = (DateTime.UtcNow - dateTime).TotalSeconds;
		return true;
	}

	private void AutoWaitTrigger(AutoJob job, int previous, int token)
	{
		Sched(() =>
		{
			if (token != autoToken || !autoRunning || autoHit.Length > 0 || AutoPrepFailedStep(job)) return;
			int limit = AutoWaitSeconds(job.HuntCn);
			var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(autoWaitBeganAt);
			var (left, crossedMinute) = TravelSchedule.AdvanceWait(limit, previous, elapsed);
			if (job.HuntCn == "顾尼图")
			{
				if (AutoGounituTick(job, left)) return;
			}
			else if (AutoActionsDone(out double since, out string what))
			{
				if (since >= TriggerGraceSeconds)
				{
					Print($"[自动前往] {autoCurrent} {what}后 {TriggerGraceSeconds} 秒没出刷新提示，判定没触发，下一只");
					autoSkipped.Add((job.HuntCn, "没触发出来", $"{what}后 {TriggerGraceSeconds} 秒没出提示（{job.World}）"));
					AutoStep();
					return;
				}
				autoStatus = $"{autoCurrent} {what}，等提示（{TriggerGraceSeconds - (int)since}s）";
			}
			else autoStatus = $"{autoCurrent} 已到点，触发动作进行中…（{left}s）";

			if (left == 0)
			{
				Print($"[自动前往] {autoCurrent} 已到点，等了 {limit} 秒没出刷新提示，下一只");
				autoSkipped.Add((job.HuntCn, "没触发出来", $"到点等了 {limit} 秒（{job.World}）"));
				AutoStep();
				return;
			}
			if (crossedMinute && DiscardMaps.ContainsKey(job.Map))
				Sched(() => AutoDiscard(job, token), TimeSpan.Zero);
			AutoWaitTrigger(job, left, token);
		}, TimeSpan.FromSeconds(1));
	}

	private void AutoPause(string reason)
	{
		if (!autoPaused)
		{
			autoRunning = false;
			autoPaused = true;
			autoToken++;
			StopAll(quiet: true);
		}
		autoPauseReason = reason;
		autoStatus = "⏸ " + reason + " · 队列已暂停";
		Print(RemainingJobs > 0
			? $"[自动前往] {reason}（队列已暂停，还剩 {RemainingJobs} 个任务，点悬浮窗「继续队列」接着跑）"
			: $"[自动前往] {reason}（没有剩余任务）");
	}

	private void AutoResume()
	{
		if (!autoRunning && RemainingJobs > 0)
		{
			autoPaused = false;
			autoPauseReason = "";
			autoRunning = true;
			autoToken++;
			autoHit = "";
			autoJob = null;
			autoStatus = "继续队列…";
			Print($"[自动前往] 继续队列（还剩 {RemainingJobs} 个任务）");
			AutoStep();
		}
	}

	private void TickTriggeredGuard()
	{
		if (!autoRunning || autoHit.Length > 0)
		{
			return;
		}
		if (this.autoJob is not { } autoJob)
		{
			return;
		}
		long num = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		if (num <= autoTriggerCheckAt)
		{
			return;
		}
		autoTriggerCheckAt = num;
		if (IsTriggered(autoJob.HuntEn, autoJob.World))
		{
			autoTriggerCheckAt = 0L;
			autoSkipped.Add((autoJob.HuntCn, "已被触发", "途中监听到该 S 已被他人触发（" + autoJob.World + "）"));
			Print($"[自动前往] {autoJob.World} · {autoJob.HuntCn} 已触发，跳过（取消寻路，去下一个）");
			autoHit = "";
			this.autoJob = null;
			autoStatus = "跳过 " + autoJob.HuntCn + "（已被触发），去下一个…";
			AutoStep();
		}
	}

	private void AutoSkipCurrent()
	{
		if (this.autoJob is not { } autoJob)
		{
			if (autoPaused)
			{
				AutoResume();
			}
			return;
		}
		autoSkipped.Add((autoJob.HuntCn, "手动跳过", "在悬浮窗点了「停止这只，去下一个」（" + autoJob.World + "）"));
		Print($"[自动前往] 停止 {autoJob.World} · {autoJob.HuntCn} 的触发，去下一个 S");
		autoHit = "";
		autoPaused = false;
		autoPauseReason = "";
		autoRunning = true;
		this.autoJob = null;
		autoStatus = "已跳过 " + autoJob.HuntCn + "，去下一个…";
		AutoStep();
	}

	private void ResetAutoRun()
	{
		autoRunning = false;
		autoPaused = false;
		autoPauseReason = "";
		autoToken++;
		autoJob = null;
		autoHit = "";
	}

	private void AutoStop()
	{
		ResetAutoRun();
		StopAll(quiet: true);
		autoStatus = "已停止";
		Print("[自动前往] 已停止");
		PrintHitReport();
		PrintSkipReport(detail: false);
	}

	private void PrintHitReport()
	{
		if (autoHits.Count != 0)
		{
			Print($"[自动前往] ✅ 已触发 {autoHits.Count} 只：" + string.Join("、", autoHits.Select(((string world, string cn) h) => h.world + " · " + h.cn)));
		}
	}

	private void AutoFinish()
	{
		ResetAutoRun();
		StopAll(quiet: true);
		int num = DistinctSkipped();
		ref string reference = ref autoStatus;
		string text;
		if (autoHits.Count > 0)
		{
			text = $"✅ 触发 {autoHits.Count} 只" + ((num > 0) ? $"，{num} 只没跑成" : "，全部跑完");
		}
		else
		{
			text = ((num > 0) ? $"全部走完（{autoTotal} 个任务，{num} 只没跑成）" : $"全部走完（{autoTotal} 个），没等到刷新提示");
		}
		reference = text;
		Print($"[自动前往] 全部走完：共 {autoTotal} 个任务");
		PrintHitReport();
		if (autoSkipped.Count > 0)
		{
			Print("");
			PrintSkipReport(detail: true);
			Print("[自动前往] 上面这些可以稍后重跑；条件窗口类的等窗口到了再来");
		}
	}

	private HudActions BuildHudActions()
	{
		return new HudActions
		{
			Primary = () =>
			{
				if (autoRunning)
				{
					AutoPause("手动暂停");
				}
				else if (RemainingJobs > 0)
				{
					AutoResume();
				}
				else
				{
					AutoStart();
				}
			},
			Skip = () =>
			{
				AutoSkipCurrent();
			},
			Stop = () =>
			{
				AutoStop();
			},
			Restart = () =>
			{
				AutoStart();
			},
			Closed = () => QueueNativeWindowClose(() => autoHudOpen = false)
		};
	}

	private HudSnapshot BuildHudSnapshot()
	{
		HudSnapshot hudSnapshot = new HudSnapshot();
		string text;
		if (autoPaused)
		{
			text = "已暂停";
		}
		else
		{
			text = (autoRunning ? "触发中" : "空闲");
		}
		hudSnapshot.Badge = "● " + text;
		hudSnapshot.Progress = $"第 {Math.Min(autoIdx, autoTotal)}/{autoTotal} · 已触发 {autoHits.Count} 只";
		if (this.autoJob is { } autoJob)
		{
			hudSnapshot.Job = autoJob.World + " · " + autoJob.HuntCn;
			string text2 = AutoTriggerShort(autoJob.HuntCn, autoJob.Map);
			hudSnapshot.Map = "「" + autoJob.Map + "」" + ((text2.Length > 0) ? (" · " + text2) : "");
			if (autoIdx < autoQueue.Count)
			{
				AutoJob autoJob2 = autoQueue[autoIdx];
				hudSnapshot.Next = $"下一个：{autoJob2.World} · {autoJob2.HuntCn}（还剩 {autoQueue.Count - autoIdx} 个）";
			}
		}
		else
		{
			hudSnapshot.Job = ((autoCurrent.Length > 0) ? autoCurrent : "还没开始触发");
			hudSnapshot.Map = "勾选服务器和 S 后点「开始自动前往」";
		}
		string text3 = autoPaused && autoPauseReason.Length > 0
			? autoPauseReason + (RemainingJobs > 0 ? "\n队列已暂停，点「继续队列」接着跑" : "\n没有剩余任务")
			: autoStatus;
		if (text3.Length > 30 && !text3.Contains('\n'))
		{
			text3 = text3.Substring(0, 30) + "\n" + text3.Substring(30);
		}
		hudSnapshot.Status = text3;
		hudSnapshot.Primary = autoRunning ? "暂停" : RemainingJobs > 0 ? "继续队列" : "重新开始";
		return hudSnapshot;
	}

	private AutoWindowActions BuildAutoWindowActions()
	{
		return new AutoWindowActions
		{
			GroupStyle = () =>
			{
				autoStyle = 1;
			},
			CardStyle = () =>
			{
				autoStyle = 2;
			},
			ToggleOnlyOpen = () =>
			{
				autoOnlyOpen = !autoOnlyOpen;
			},
			ToggleAllWorlds = () =>
			{
				autoAllWorlds = !autoAllWorlds;
			},
			ToggleHud = () =>
			{
				autoHudOpen = !autoHudOpen;
			},
			SelectAllWorlds = () =>
			{
				if (srankData?.data is { } snapshotData)
				{
					string[] worlds = snapshotData.worlds;
					foreach (string text in worlds)
					{
						if (text.Length > 0)
						{
							autoWorlds.Add(text);
						}
					}
				}
			},
			ClearWorlds = () =>
			{
				autoWorlds.Clear();
			},
			ToggleWorld = (string w) =>
			{
				if (!autoWorlds.Remove(w))
				{
					autoWorlds.Add(w);
				}
			},
			ToggleHunt = (string k) =>
			{
				if (!autoHunts.Remove(k))
				{
					autoHunts.Add(k);
				}
			},
			ClearHit = () =>
			{
				autoHit = "";
				autoHits.Clear();
			},
			PrevPage = () =>
			{
				if (autoNativePage > 0)
				{
					autoNativePage--;
				}
			},
			NextPage = () =>
			{
				autoNativePage++;
			},
			StartStop = () =>
			{
				if (autoRunning) AutoStop();
				else if (RemainingJobs > 0) AutoResume();
				else AutoStart();
			},
			Closed = () => QueueNativeWindowClose(() => autoRunOpen = false)
		};
	}

	private AutoWindowSnapshot BuildAutoWindowSnapshot()
	{
		AutoWindowSnapshot autoWindowSnapshot = new AutoWindowSnapshot();
		var snapshotData = srankData?.data;
		autoWindowSnapshot.Ready = snapshotData != null;
		autoWindowSnapshot.StyleGroup = autoStyle == 1;
		autoWindowSnapshot.StyleCard = autoStyle == 2;
		autoWindowSnapshot.OnlyOpen = autoOnlyOpen;
		autoWindowSnapshot.AllWorlds = autoAllWorlds;
		autoWindowSnapshot.HudOpen = autoHudOpen;
		if (autoHit.Length > 0 || autoHits.Count > 0)
		{
			autoWindowSnapshot.ShowHitBar = true;
			autoWindowSnapshot.Hit1 = (autoHit.Length > 0 ? "✅ 触发成功" : $"✅ 已触发 {autoHits.Count} 只")
				+ (autoPaused && RemainingJobs > 0 ? " · 队列已暂停（悬浮窗里继续）" : "");
			autoWindowSnapshot.Hit2 = ((autoHit.Length > 0) ? ("「" + autoHit + "」") : string.Join("、", from h in autoHits.Skip(Math.Max(0, autoHits.Count - 3))
				select h.cn));
		}
		List<string> list = ((snapshotData != null) ? snapshotData.worlds.Where((string w) => w.Length > 0).ToList() : new List<string>());
		autoWindowSnapshot.WorldCaption = (boardCenters.Length > 1 ? currentDc + " · " : "") + (autoAllWorlds ? $"共 {list.Count} 服 · 每只 S 只去进闸的服（只看开闸：{(autoOnlyOpen ? "开" : "关")}）" : $"服务器（已选 {autoWorlds.Count}/{list.Count}）· 点服名勾选");
		foreach (string item in list.Take(16))
		{
			autoWindowSnapshot.Worlds.Add(item);
			autoWindowSnapshot.WorldOn.Add(autoWorlds.Contains(item));
		}
		int count = autoQueue.Count;
		int value = Math.Max(0, count - autoIdx);
		autoWindowSnapshot.QueueTitle = ((count == 0) ? "当前排队 · 还没生成队列（选好服务器和 S 怪后点底部开始）" : $"当前排队 · 共 {count} 个 / 剩 {value} 个");
		for (int num = Math.Max(0, Math.Min(autoIdx - 2, count - 6)); num < count; num++)
		{
			if (autoWindowSnapshot.QueueLines.Count >= 6)
			{
				break;
			}
			AutoJob autoJob = autoQueue[num];
			bool num2 = autoRunning && num == autoIdx - 1;
			bool flag = num < autoIdx - 1;
			string value2;
			if (num2)
			{
				value2 = "▶";
			}
			else
			{
				value2 = (flag ? "✓" : "·");
			}
			autoWindowSnapshot.QueueLines.Add($"{value2} {num + 1,2}. {autoJob.World} · {autoJob.HuntCn}（{autoJob.Map}）");
		}
		if (snapshotData != null)
		{
			long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
			HuntData[] hunts = snapshotData.hunts;
			Dictionary<string, (string state, double eta, double pct)> states = new Dictionary<string, (string, double, double)>(StringComparer.Ordinal);
			HuntData[] array = hunts;
			foreach (HuntData huntData in array)
			{
				states[huntData.cn] = BestStateOf(huntData, now);
			}
			IEnumerable<HuntData> source = hunts.Where((HuntData x) => !Visibility.IsHidden(x.en) && AutoShown(x, states));
			foreach (HuntData item2 in ((autoStyle == 1) ? source.OrderBy((HuntData x) => x.patch).ThenBy((HuntData x) => x.cn, StringComparer.Ordinal) : source.OrderBy((HuntData x) => x.cn, StringComparer.Ordinal)).ToList())
			{
				(string, double, double) tuple = (states.TryGetValue(item2.cn, out (string, double, double) value3) ? value3 : ("unknown", 0.0, 0.0));
				var list2 = ((autoAllWorlds && tuple.Item1 == "open") ? OpenWorldsOf(item2, now) : null);
				string right;
				if (list2 != null && list2.Count > 0)
				{
					right = WorldsHint(list2);
				}
				else if (tuple.Item1 == "open")
				{
					right = $"开闸 {tuple.Item3:0}%";
				}
				else
				{
					right = ((tuple.Item1 == "cd") ? ("冷却 " + TimeText(tuple.Item2)) : "已过窗");
				}
				autoWindowSnapshot.Hunts.Add(new AutoHuntRow
				{
					Key = item2.cn,
					Label = item2.cn,
					Right = right,
					Checked = autoHunts.Contains(item2.cn)
				});
			}
		}
		autoWindowSnapshot.PageCount = Math.Max(1, (autoWindowSnapshot.Hunts.Count + 16 - 1) / 16);
		if (autoNativePage < 0)
		{
			autoNativePage = 0;
		}
		if (autoNativePage >= autoWindowSnapshot.PageCount)
		{
			autoNativePage = autoWindowSnapshot.PageCount - 1;
		}
		autoWindowSnapshot.Page = autoNativePage;
		autoWindowSnapshot.Hints = (autoRunning ? "队列运行中 · 暂停 / 继续 / 停止在「触发悬浮窗」里操作" : ("环境检测：vnavmesh " + (VnavReady() ? "✓" : "✗") + " | DailyRoutines 跨界传送 | GatherBuddyReborn"));
		autoWindowSnapshot.RunLabel = autoRunning ? "停止" : RemainingJobs > 0 ? "继续队列" : "开始自动前往";
		if (autoAllWorlds && autoOnlyOpen)
		{
			autoWindowSnapshot.Counts = $"全部 {list.Count} 服 · 已选 {autoHunts.Count} 只（先跑本服）";
		}
		else if (autoAllWorlds)
		{
			autoWindowSnapshot.Counts = $"全部 {list.Count} 服 × {autoHunts.Count} 只 = {list.Count * autoHunts.Count} 个任务";
		}
		else if (autoOnlyOpen)
		{
			autoWindowSnapshot.Counts = $"{autoWorlds.Count} 服 · 已选 {autoHunts.Count} 只（只跑开闸的）";
		}
		else
		{
			autoWindowSnapshot.Counts = $"{autoWorlds.Count} 服 × {autoHunts.Count} 只 = {autoWorlds.Count * autoHunts.Count} 个任务";
		}
		autoWindowSnapshot.Status = ((autoStatus.Length > 64) ? autoStatus.Substring(0, 64) : autoStatus);
		if (autoSkipped.Count > 0)
		{
			autoWindowSnapshot.Skipped = $"没跑成 {DistinctSkipped()} 只：" + string.Join(" / ", from x in autoSkipped
				group x by x.kind into g
				select $"{g.Key} {g.Select(((string cn, string kind, string detail) x) => x.cn).Distinct().Count()}");
		}
		return autoWindowSnapshot;
	}

	private bool AutoShown(HuntData x, Dictionary<string, (string state, double eta, double pct)> states)
	{
		if (AutoMapOk(x))
		{
			if (autoOnlyOpen)
			{
				if (states.TryGetValue(x.cn, out (string, double, double) value))
				{
					return value.Item1 == "open";
				}
				return false;
			}
			return true;
		}
		return false;
	}

	private (string state, double eta, double pct) BestStateOf(HuntData h, long now)
	{
		(string, double, double) result = ("unknown", 0.0, 0.0);
		int num = 9;
		WorldDeath[] worlds = h.worlds;
		foreach (WorldDeath worldDeath in worlds)
		{
			if (autoAllWorlds || autoWorlds.Count <= 0 || autoWorlds.Contains(worldDeath.world))
			{
				var tuple = CalcState(h, worldDeath, now);
				int num2 = tuple.Item1 switch
				{
					"open" => 0,
					"cd" => 1,
					"over" => 2,
					_ => 3,
				};
				if (num2 < num)
				{
					num = num2;
					result = (tuple.Item1, tuple.Item2, tuple.Item3);
				}
			}
		}
		return result;
	}

	private static string TimeText(double seconds)
	{
		if (seconds <= 0.0)
		{
			return "—";
		}
		TimeSpan timeSpan = TimeSpan.FromSeconds(seconds);
		if (timeSpan.TotalHours >= 1.0)
		{
			return $"{(int)timeSpan.TotalHours}h{timeSpan.Minutes:00}m";
		}
		return $"{timeSpan.Minutes}m{timeSpan.Seconds:00}s";
	}
}
