using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dalamud.Game.Chat;

namespace SrankFlag;

public sealed partial class Plugin
{
	private sealed class SonarKillFile
	{
		public Dictionary<string, double> kills { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);

		public List<SonarKillRecord> recent { get; set; } = new List<SonarKillRecord>();
	}

	private sealed class SonarKillRecord
	{
		public double at { get; set; }

		public double kill { get; set; }

		public double old { get; set; }

		public string dc { get; set; } = "";

		public string world { get; set; } = "";

		public string cn { get; set; } = "";

		public string en { get; set; } = "";

		public string map { get; set; } = "";

		public double oldPct { get; set; }

		public double newPct { get; set; }
	}

	private sealed record SonarHit(string Head, string World, double X, double Y, double SeenAt, bool IsKill, bool IsReset = false);

	private static readonly Regex SonarKillRx = new Regex("^\\s*(?:(?:\\(|\\[|（)\\s*Sonar\\s*(?:\\)|\\]|）)\\s*|Sonar\\s*:\\s*)?Rank\\s+S\\s*:\\s*(?<head>[^<>()]+?)\\s*\\(\\s*(?<x>\\d{1,2}(?:\\.\\d+)?)\\s*,\\s*(?<y>\\d{1,2}(?:\\.\\d+)?)\\s*\\)\\s*<\\s*(?<world>[^<>]+?)\\s*>\\s*was\\s+just\\s+killed\\s*\\.?\\s*\\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex SonarSpawnRx = new Regex("^\\s*(?:(?:\\(|\\[|（)\\s*Sonar\\s*(?:\\)|\\]|）)\\s*|Sonar\\s*:\\s*)?Rank\\s+S\\s*:\\s*(?<head>[^<>()]+?)\\s*\\(\\s*(?<x>\\d{1,2}(?:\\.\\d+)?)\\s*,\\s*(?<y>\\d{1,2}(?:\\.\\d+)?)\\s*\\)\\s*<\\s*(?<world>[^<>]+?)\\s*>\\s*\\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex SonarResetRx = new Regex("^\\s*(?:(?:\\(|\\[|（)\\s*Sonar\\s*(?:\\)|\\]|）)\\s*|Sonar\\s*:\\s*)?Rank\\s+S\\s*:\\s*(?<head>[^<>()]+?)\\s*\\(\\s*(?<x>\\d{1,2}(?:\\.\\d+)?)\\s*,\\s*(?<y>\\d{1,2}(?:\\.\\d+)?)\\s*\\)\\s*<\\s*(?<world>[^<>]+?)\\s*>\\s*(?:was\\s+just\\s+)?(?:reset|despawned|evaded|disengaged|leashed|脱战|重置)\\s*[.!。]?\\s*\\z", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private const string SonarCacheFile = "sonar_kills.json";

	private const double SonarDedupeSeconds = 30.0;

	private readonly Dictionary<string, double> sonarKills = new Dictionary<string, double>(StringComparer.Ordinal);

	private readonly Dictionary<string, double> sonarSeen = new Dictionary<string, double>(StringComparer.Ordinal);

	private readonly Dictionary<string, double> sonarSpawnSeen = new Dictionary<string, double>(StringComparer.Ordinal);

	private readonly Dictionary<string, double> sonarResetSeen = new Dictionary<string, double>(StringComparer.Ordinal);

	private readonly List<SonarKillRecord> sonarRecent = new List<SonarKillRecord>();

	private bool sonarKillsLoaded;

	private bool sonarProbeOk;

	private double sonarProbeAt;

	private int sonarUnmatched;

	private string sonarUnmatchedSample = "";

	private string SonarCachePath => Path.Combine(pluginDirectory, SonarCacheFile);

	private void OnSonarKillChatMessage(IHandleableChatMessage msg)
	{
		try
		{
			string text = msg?.Message?.TextValue ?? string.Empty;
			int length = text.Length;
			bool flag = ((length < 24 || length > 200) ? true : false);
			if (flag || text.IndexOf("Rank S:", StringComparison.Ordinal) < 0)
			{
				return;
			}
			string text2 = CleanSonarText(text);
			bool flag2 = text2.IndexOf("was just killed", StringComparison.Ordinal) >= 0;
			bool isReset = false;
			Match match;
			if (flag2)
			{
				match = SonarKillRx.Match(text2);
			}
			else
			{
				match = SonarResetRx.Match(text2);
				isReset = match.Success;
				if (!match.Success)
				{
					match = SonarSpawnRx.Match(text2);
				}
			}
			double result;
			double result2;
			if (!match.Success)
			{
				if (flag2)
				{
					NoteSonarUnmatched(text2);
				}
			}
			else if (double.TryParse(match.Groups["x"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.TryParse(match.Groups["y"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out result2))
			{
				SonarHit hit = new SonarHit(match.Groups["head"].Value.Trim(), match.Groups["world"].Value.Trim(), result, result2, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), flag2, isReset);
				framework.RunOnTick(() =>
				{
					ApplySonarHit(hit);
				});
			}
		}
		catch (Exception ex)
		{
			try
			{
				log.Warning("[SrankFlag.Sonar] 聊天解析异常：" + ex.Message);
			}
			catch
			{
			}
		}
	}

	private static string CleanSonarText(string raw)
	{
		StringBuilder stringBuilder = new StringBuilder(raw.Length);
		foreach (char c in raw)
		{
			if (c < '\ue000' || c > '\uf8ff')
			{
				bool flag;
				switch (c)
				{
				case '\t':
				case '\n':
				case '\r':
				case '\u00a0':
				case '\u2007':
				case '\u202f':
				case '\u3000':
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (flag)
				{
					stringBuilder.Append(' ');
				}
				else
				{
					stringBuilder.Append(c);
				}
			}
		}
		return stringBuilder.ToString().Trim();
	}

	private void NoteSonarUnmatched(string text)
	{
		sonarUnmatched++;
		if (sonarUnmatchedSample.Length == 0)
		{
			sonarUnmatchedSample = ((text.Length > 160) ? text.Substring(0, 160) : text);
		}
		if (sonarUnmatched <= 3)
		{
			log.Information("[SrankFlag.Sonar] 疑似播报但未匹配（已忽略）：" + sonarUnmatchedSample);
		}
	}

	private void ApplySonarHit(SonarHit hit)
	{
		try
		{
			if (hit.Head.IndexOf("__PROBE__", StringComparison.Ordinal) >= 0)
			{
				sonarProbeOk = true;
				log.Information("[SrankFlag.Sonar] 链路自检通过：ChatGui.ChatMessage 能收到 Sonar 的聊天输出");
			}
			else
			{
				if (hit.X < 0.0 || hit.X > 42.0 || hit.Y < 0.0 || hit.Y > 42.0)
				{
					return;
				}
				int length = hit.World.Length;
				bool flag = ((length > 20 || length == 0) ? true : false);
				bool flag2 = flag;
				if (!flag2)
				{
					int length2 = hit.Head.Length;
					bool flag3 = ((length2 > 80 || length2 == 0) ? true : false);
					flag2 = flag3;
				}
				if (flag2)
				{
					return;
				}
				var list = srankData?.dcs;
				if (list == null || list.Count <= 0)
				{
					return;
				}
				string worldKey = Normalize(hit.World);
				List<SnapshotData> list2 = list.Where((SnapshotData d) => d.worlds.Any((string w) => string.Equals(Normalize(w), worldKey, StringComparison.OrdinalIgnoreCase))).ToList();
				if (list2.Count != 1)
				{
					log.Information("[SrankFlag.Sonar] 服名不在白名单或归属多区，忽略：" + hit.World);
					return;
				}
				SnapshotData snapshotData = list2[0];
				string headKey = Normalize(hit.Head);
				var huntData = snapshotData.hunts.FirstOrDefault((HuntData h) => string.Equals(Normalize(h.cn + h.map), headKey, StringComparison.OrdinalIgnoreCase) || string.Equals(Normalize(h.en + h.map), headKey, StringComparison.OrdinalIgnoreCase));
				if (huntData == null)
				{
					sonarUnmatched++;
					log.Information("[SrankFlag.Sonar] 怪名/地图不在白名单，忽略：" + hit.Head);
					return;
				}
				var worldDeath = huntData.worlds.FirstOrDefault((WorldDeath w) => string.Equals(Normalize(w.world), worldKey, StringComparison.OrdinalIgnoreCase));
				if (worldDeath == null)
				{
					return;
				}
				string key = snapshotData.dc + "|" + huntData.en + "|" + worldDeath.world;
				if (hit.IsReset)
				{
					if (!sonarResetSeen.TryGetValue(key, out var value) || !(hit.SeenAt - value < SonarDedupeSeconds))
					{
						sonarResetSeen[key] = hit.SeenAt;
						bool flag4 = ClearTriggered(huntData.en, worldDeath.world, "Sonar 脱战/重置播报");
						nativeHud?.ForceMainRefresh();
						log.Information($"[SrankFlag.Sonar] 脱战/重置 {snapshotData.dc}/{worldDeath.world} {huntData.cn}({huntData.en}) → " + (flag4 ? "解除「已被触发」拉黑" : "本来就没拉黑，忽略"));
					}
				}
				else if (!hit.IsKill)
				{
					if (!sonarSpawnSeen.TryGetValue(key, out var value2) || !(hit.SeenAt - value2 < SonarDedupeSeconds))
					{
						sonarSpawnSeen[key] = hit.SeenAt;
						history?.Add(huntData.cn, worldDeath.world, huntData.map, HistoryEventType.Spawn, HistorySource.Sonar, hit.SeenAt);
						nativeHud?.ForceHistoryRefresh();
						MarkTriggered(huntData.en, worldDeath.world, worldDeath.lastDeath, hit.SeenAt, "Sonar 出生播报", SourceSonar);
						log.Information($"[SrankFlag.Sonar] 出生播报 {snapshotData.dc}/{worldDeath.world} {huntData.cn}({huntData.en}) · 记历史 + 拉黑，实时状态不变");
					}
				}
				else
				{
					if (sonarSeen.TryGetValue(key, out var value3) && hit.SeenAt - value3 < SonarDedupeSeconds)
					{
						return;
					}
					sonarSeen[key] = hit.SeenAt;
					double lastDeath = worldDeath.lastDeath;
					if (hit.SeenAt <= lastDeath)
					{
						log.Information($"[SrankFlag.Sonar] 忽略较旧时间：{snapshotData.dc}/{worldDeath.world} {huntData.cn} 本地={hit.SeenAt:0} 现有={lastDeath:0}");
						return;
					}
					double seenAt = hit.SeenAt;
					double num = ((lastDeath > 0.0) ? Calc(lastDeath, seenAt, huntData.cd, huntData.win).Pct : 0.0);
					worldDeath.lastDeath = seenAt;
					worldDeath.isMaint = false;
					double item = Calc(seenAt, seenAt, huntData.cd, huntData.win).Pct;
					if (huntData.worlds.Length != 0)
					{
						double num2 = huntData.worlds.Max((WorldDeath w) => w.lastDeath);
						if (num2 > huntData.lastDeath)
						{
							huntData.lastDeath = num2;
						}
					}
					sonarKills[key] = seenAt;
					sonarRecent.Insert(0, new SonarKillRecord
					{
						at = seenAt,
						kill = seenAt,
						old = lastDeath,
						dc = snapshotData.dc,
						world = worldDeath.world,
						cn = huntData.cn,
						en = huntData.en,
						map = huntData.map,
						oldPct = num,
						newPct = item
					});
					if (sonarRecent.Count > 40)
					{
						sonarRecent.RemoveRange(40, sonarRecent.Count - 40);
					}
					SaveSonarKills();
					history?.Add(huntData.cn, worldDeath.world, huntData.map, HistoryEventType.Kill, HistorySource.Sonar, seenAt);
					nativeHud?.ForceHistoryRefresh();
					ClearTriggered(huntData.en, worldDeath.world, "Sonar 击杀播报", seenAt);
					nativeHud?.ForceMainRefresh();
					log.Information($"[SrankFlag.Sonar] 实时击杀 {snapshotData.dc}/{worldDeath.world} {huntData.cn}({huntData.en}) lastDeath {lastDeath:0} → {seenAt:0}（+{seenAt - lastDeath:0}s） 概率 {num:0.0}% → {item:0.0}% · 已强制刷新主窗");
				}
			}
		}
		catch (Exception ex)
		{
			try
			{
				log.Warning("[SrankFlag.Sonar] 写入实时击杀失败：" + ex.Message);
			}
			catch
			{
			}
		}
	}

	private void LoadSonarKills()
	{
		if (sonarKillsLoaded)
		{
			return;
		}
		sonarKillsLoaded = true;
		try
		{
			if (!File.Exists(SonarCachePath))
			{
				return;
			}
			var sonarKillFile = JsonSerializer.Deserialize<SonarKillFile>(File.ReadAllText(SonarCachePath));
			if (sonarKillFile == null)
			{
				return;
			}
			if (sonarKillFile.kills != null)
			{
				foreach (KeyValuePair<string, double> kill in sonarKillFile.kills)
				{
					if (kill.Value > 0.0)
					{
						sonarKills[kill.Key] = kill.Value;
					}
				}
			}
			if (sonarKillFile.recent != null)
			{
				sonarRecent.AddRange(sonarKillFile.recent.Take(40));
				sonarRecent.Sort((SonarKillRecord a, SonarKillRecord b) => b.at.CompareTo(a.at));
			}
		}
		catch (Exception ex)
		{
			log.Warning("[SrankFlag.Sonar] 读缓存失败：" + ex.Message);
		}
	}

	private void SaveSonarKills()
	{
		try
		{
			SonarKillFile value = new SonarKillFile
			{
				kills = sonarKills,
				recent = sonarRecent
			};
			File.WriteAllText(SonarCachePath, JsonSerializer.Serialize(value, PrettyJson));
		}
		catch (Exception ex)
		{
			log.Warning("[SrankFlag.Sonar] 写缓存失败：" + ex.Message);
		}
	}

	private void ApplySonarKills()
	{
		try
		{
			LoadSonarKills();
			if (sonarKills.Count == 0)
			{
				return;
			}
			var list = srankData?.dcs;
			if (list == null || list.Count <= 0)
			{
				return;
			}
			foreach (SnapshotData item in list)
			{
				HuntData[] hunts = item.hunts;
				foreach (HuntData huntData in hunts)
				{
					bool flag = false;
					WorldDeath[] worlds = huntData.worlds;
					foreach (WorldDeath worldDeath in worlds)
					{
						string key = item.dc + "|" + huntData.en + "|" + worldDeath.world;
						if (sonarKills.TryGetValue(key, out var value) && value > worldDeath.lastDeath)
						{
							worldDeath.lastDeath = value;
							worldDeath.isMaint = false;
							flag = true;
						}
					}
					if (flag && huntData.worlds.Length != 0)
					{
						double num = huntData.worlds.Max((WorldDeath w) => w.lastDeath);
						if (num > huntData.lastDeath)
						{
							huntData.lastDeath = num;
						}
					}
				}
			}
		}
		catch (Exception ex)
		{
			log.Warning("[SrankFlag.Sonar] 回放本地击杀缓存失败：" + ex.Message);
		}
	}

	private void SonarCommand(string sub)
	{
		LoadSonarKills();
		switch (sub)
		{
		case "probe":
			sonarProbeOk = false;
			sonarProbeAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
			framework.RunOnFrameworkThread(() =>
			{
				try
				{
					chatGui.Print("(Sonar) Rank S: __PROBE__ 测试地图 ( 1.0 , 1.0 ) <水晶塔> was just killed");
				}
				catch
				{
				}
			});
			Print("已发出链路自检消息；2 秒后敲 /水桶 sonar 看「链路自检」。这条不会写入击杀数据。");
			return;
		case "test":
			Print("— Sonar 正则自检（只解析，不写任何数据）—");
			Print(SonarDryRun("Rank S: 盐和光 \ue0bb基拉巴尼亚湖区 ( 10.3 , 34.0 ) <晨曦王座> was just killed", "kill"));
			Print(SonarDryRun("(Sonar) Rank S: 戾虫 \ue0bb雷克兰德 ( 25.4  , 24.4 ) <\ue05d旅人栈桥>", "spawn"));
			Print(SonarDryRun("Rank S: 盐和光 \ue0bb基拉巴尼亚湖区 ( 10.3 , 34.0 ) <晨曦王座> despawned", "reset"));
			Print(SonarDryRun("Rank A: 戾虫 \ue0bb雷克兰德 ( 25.4 , 24.4 ) <旅人栈桥> was just killed", "drop"));
			Print(SonarDryRun("哈哈我刚才也看到 Rank S: 盐和光 <晨曦王座> was just killed 啦", "drop"));
			Print(SonarDryRun("Rank S: 盐和光 \ue0bb基拉巴尼亚湖区 ( 10.3 , 34.0 ) <晨曦王座> was just killed 快去", "drop"));
			return;
		case "clear":
			sonarKills.Clear();
			sonarRecent.Clear();
			SaveSonarKills();
			Print("已清空本地实时击杀缓存（不影响 srank_live.json / srank_data.json）");
			return;
		}
		Print($"— Sonar 实时击杀监听 — 缓存 {sonarKills.Count} 条 · 最近记录 {sonarRecent.Count} 条");
		string text = ((sonarProbeAt > 0.0) ? DateTimeOffset.FromUnixTimeSeconds((long)sonarProbeAt).ToLocalTime().ToString("MM-dd HH:mm:ss") : "未发过");
		Print("链路自检：" + (sonarProbeOk ? ("已收到 Chat.Print 输出，监听可用（" + text + "）") : "未验证（敲 /水桶 sonar probe 可验证 ChatMessage 是否收得到 Sonar 消息）"));
		if (sonarUnmatched > 0)
		{
			Print($"未匹配播报 {sonarUnmatched} 条，最近：{sonarUnmatchedSample}");
		}
		if (sonarRecent.Count == 0)
		{
			Print("还没有捕获到击杀播报。/水桶 sonar test 可验证正则，/水桶 sonar probe 可验证链路。");
			return;
		}
		foreach (SonarKillRecord item in sonarRecent.Take(8))
		{
			string value = DateTimeOffset.FromUnixTimeSeconds((long)item.at).ToLocalTime().ToString("MM-dd HH:mm:ss");
			Print($"{value} {item.dc}/{item.world} {item.cn}：站点 {item.old:0} → 本地 {item.kill:0}（差 {item.kill - item.old:0}s） 概率 {item.oldPct:0.0}% → {item.newPct:0.0}%");
		}
	}

	private string SonarDryRun(string raw, string expect)
	{
		string input = CleanSonarText(raw);
		Match match = SonarKillRx.Match(input);
		Match match2 = SonarResetRx.Match(input);
		Match match3 = SonarSpawnRx.Match(input);
		string text;
		if (match.Success)
		{
			text = "kill";
		}
		else if (match2.Success)
		{
			text = "reset";
		}
		else
		{
			text = (match3.Success ? "spawn" : "drop");
		}
		string value = ((text == expect) ? "[OK]" : "[NG]");
		Match match4;
		if (match.Success)
		{
			match4 = match;
		}
		else
		{
			match4 = (match2.Success ? match2 : match3);
		}
		string value2 = (match4.Success ? $"{text} head=[{match4.Groups["head"].Value.Trim()}] world=[{match4.Groups["world"].Value.Trim()}] ({match4.Groups["x"].Value},{match4.Groups["y"].Value})" : "已丢弃");
		string value3 = expect switch
		{
			"kill" => "击杀",
			"spawn" => "出生",
			"reset" => "脱战/重置",
			_ => "丢弃",
		};
		return $"{value} 期望{value3} · {value2}";
	}
}
