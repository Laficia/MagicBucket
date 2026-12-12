using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SrankFlag;

internal sealed class SrankHistory
{
	internal const int MaxRecords = 100;

	internal const int PageSize = 24;

	private const string FileName = "srank_history.json";

	private const double DedupeSeconds = 15.0;

	private static readonly JsonSerializerOptions JsonOpts = new JsonSerializerOptions
	{
		WriteIndented = true,
		Converters = { (JsonConverter)new JsonStringEnumConverter() }
	};

	private readonly BatchedSave gate;

	private readonly List<HistoryRecord> records = new List<HistoryRecord>();

	private readonly Dictionary<string, bool> openStates = new Dictionary<string, bool>(StringComparer.Ordinal);

	private readonly string path;

	private readonly Action<string> log;

	internal SrankHistory(string pluginDirectory, Action<string> log)
	{
		path = Path.Combine(pluginDirectory, FileName);
		this.log = log;
		gate = new BatchedSave(Save);
		Load();
	}

	internal IDisposable DeferWrites() => gate.Defer();

	internal bool Add(string monster, string server, string map, HistoryEventType type, HistorySource source, double eventTime)
	{
		try
		{
			lock (gate)
			{
				return AddLocked(monster, server, map, type, source, eventTime);
			}
		}
		catch (Exception ex)
		{
			try
			{
				log("[SrankFlag.History] 写入失败：" + ex.Message);
			}
			catch
			{
			}
			return false;
		}
	}

	internal void NoteOpenState(string key, bool openNow, string monster, string server, string map, double eventTime,HistorySource source=HistorySource.MainSite)
	{
		if (key.Length == 0)
		{
			return;
		}
		try
		{
			lock (gate)
			{
				if (!openStates.TryGetValue(key, out var value))
				{
					openStates[key] = openNow;
				}
				else if (value != openNow)
				{
					openStates[key] = openNow;
					if (openNow)
					{
						AddLocked(monster, server, map, HistoryEventType.Spawn, source, eventTime);
					}
				}
			}
		}
		catch (Exception ex)
		{
			try
			{
				log("[SrankFlag.History] 进闸状态跟踪失败：" + ex.Message);
			}
			catch
			{
			}
		}
	}

	private bool AddLocked(string monster, string server, string map, HistoryEventType type, HistorySource source, double eventTime)
	{
		if (string.IsNullOrEmpty(monster) || string.IsNullOrEmpty(server) || !double.IsFinite(eventTime) || eventTime <= 0)
		{
			return false;
		}
		// An old report may be replayed on every refresh. Avoid rewriting the same full file.
		if (records.Count == MaxRecords && eventTime <= records[^1].EventTime)
		{
			return false;
		}
		var record = new HistoryRecord
		{
			MonsterName = monster,
			ServerName = server,
			MapName = (map ?? ""),
			EventType = type,
			Source = source,
			EventTime = eventTime
		};
		if (IsDuplicate(record))
		{
			return false;
		}
		int index = records.FindIndex(existing => existing.EventTime < eventTime);
		records.Insert(index < 0 ? records.Count : index, record);
		if (records.Count > MaxRecords)
		{
			records.RemoveAt(MaxRecords);
		}
		gate.Request();
		return true;
	}

	private bool IsDuplicate(HistoryRecord record) =>
		records.Any(existing => existing.EventType == record.EventType && existing.Source == record.Source
			&& existing.MonsterName == record.MonsterName && existing.ServerName == record.ServerName
			&& Math.Abs(existing.EventTime - record.EventTime) <= DedupeSeconds);

	internal HistorySnapshot Snapshot(HistoryFilter filter, int page)
	{
		HistorySnapshot historySnapshot = new HistorySnapshot
		{
			Filter = filter
		};
		lock (gate)
		{
			historySnapshot.AllTotal = records.Count;
			IEnumerable<HistoryRecord> source = records;
			switch (filter)
			{
			case HistoryFilter.KillOnly:
				source = source.Where((HistoryRecord r) => r.EventType == HistoryEventType.Kill);
				break;
			case HistoryFilter.SpawnOnly:
				source = source.Where((HistoryRecord r) => r.EventType == HistoryEventType.Spawn);
				break;
			case HistoryFilter.SonarOnly:
				source = source.Where((HistoryRecord r) => r.Source == HistorySource.Sonar);
				break;
			case HistoryFilter.MainSiteOnly:
				source = source.Where((HistoryRecord r) => r.Source == HistorySource.MainSite);
				break;
			}
			List<HistoryRecord> list = source.ToList();
			historySnapshot.Total = list.Count;
			historySnapshot.PageCount = Math.Max(1, (historySnapshot.Total + PageSize - 1) / PageSize);
			historySnapshot.Page = Math.Clamp(page, 0, historySnapshot.PageCount - 1);
			foreach (HistoryRecord item in list.Skip(historySnapshot.Page * PageSize).Take(PageSize))
			{
				historySnapshot.Rows.Add(item);
			}
			string selection = historySnapshot.Total == 0 ? "当前筛选无记录" : $"筛选后 {historySnapshot.Total} 条 · 第 {historySnapshot.Page + 1}/{historySnapshot.PageCount} 页";
			historySnapshot.Status = $"共 {historySnapshot.AllTotal} 条 · {selection} · 上限 {MaxRecords} 条";
			return historySnapshot;
		}
	}

	internal void Clear()
	{
		lock (gate)
		{
			records.Clear();
			gate.Request();
		}
	}

	private void Load()
	{
		try
		{
			if (!File.Exists(path))
			{
				return;
			}
			var list = JsonSerializer.Deserialize<List<HistoryRecord?>>(File.ReadAllText(path), JsonOpts);
			if (list == null)
			{
				return;
			}
			foreach (var item in list.OfType<HistoryRecord>().OrderByDescending(record => record.EventTime))
			{
				if (string.IsNullOrEmpty(item.MonsterName) || string.IsNullOrEmpty(item.ServerName)
					|| !double.IsFinite(item.EventTime) || item.EventTime <= 0 || IsDuplicate(item))
				{
					continue;
				}
				item.MapName ??= "";
				records.Add(item);
				if (records.Count == MaxRecords)
				{
					break;
				}
			}
			if (!records.SequenceEqual(list))
			{
				gate.Request();
			}
		}
		catch (Exception ex)
		{
			try
			{
				log("[SrankFlag.History] 读历史失败（忽略，从空列表开始）：" + ex.Message);
			}
			catch
			{
			}
			records.Clear();
		}
	}

	private void Save()
	{
		string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try
		{
			File.WriteAllText(pending, JsonSerializer.Serialize(records, JsonOpts));
			File.Move(pending, path, overwrite: true);
		}
		catch (Exception ex)
		{
			try
			{
				log("[SrankFlag.History] 写历史失败：" + ex.Message);
			}
			catch
			{
			}
		}
		finally
		{
			try { File.Delete(pending); }
			catch (IOException) { }
			catch (UnauthorizedAccessException) { }
		}
	}
}
