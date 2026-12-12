using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SrankFlag;

public sealed partial class Plugin
{
	private void StartServer()
	{
		try
		{
			listener = new TcpListener(IPAddress.Loopback, Port);
			try
			{
				listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, optionValue: true);
			}
			catch
			{
			}
			listener.Start();
			var server = listener;
			var token = cts.Token;
			_ = Task.Run(() => AcceptLoopAsync(server, token));
			log.Information($"[SrankFlag] listening on 127.0.0.1:{Port}");
			Print($"已就绪，接口 127.0.0.1:{Port}（窗口里点触发点即可开图插旗）");
		}
		catch (Exception ex)
		{
			log.Error(ex, "[SrankFlag] listen failed");
			Print($"接口启动失败（端口 {Port} 被占用？）：{ex.Message}");
		}
	}

	private async Task AcceptLoopAsync(TcpListener server, CancellationToken token)
	{
		while (!token.IsCancellationRequested)
		{
			try
			{
				var client = await server.AcceptTcpClientAsync(token).ConfigureAwait(false);
				_ = HandleAsync(client, token);
			}
			catch (Exception) when (token.IsCancellationRequested) { break; }
			catch (SocketException ex)
			{
				log.Warning(ex, "[SrankFlag] 本地接口接收失败，稍后重试");
				await Task.Delay(1000).ConfigureAwait(false);
			}
		}
	}

	private async Task HandleAsync(TcpClient client, CancellationToken token)
	{
		using (client)
		{
			try
			{
				client.NoDelay = true;
				using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
				timeout.CancelAfter(TimeSpan.FromSeconds(15));
				NetworkStream stream = client.GetStream();
				var (method, path, body) = await LocalHttpRequest.ReadAsync(stream, timeout.Token).ConfigureAwait(false);
				token.ThrowIfCancellationRequested();
				if (method == null)
				{
					return;
				}
				if (method == "OPTIONS")
				{
					await WriteAsync(stream, 204, "{}");
					return;
				}
				if (path.StartsWith("/data", StringComparison.OrdinalIgnoreCase))
				{
					if (srankData == null)
					{
						await WriteAsync(stream, 404, Json(ok: false, "数据未加载"));
					}
					else
					{
						await WriteAsync(stream, 200, JsonSerializer.Serialize(srankData));
					}
					return;
				}
				if (path.StartsWith("/ping", StringComparison.OrdinalIgnoreCase))
				{
					var state = await framework.RunOnFrameworkThread(() => new
					{
						ok = true,
						name = "SrankFlag",
						version = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "?",
						world = CurrentWorldName(),
						instance = GetCurrentInstance(),
						territory = clientState.TerritoryType,
						autoSummon = autoSummonMinion,
						autoLeave = autoLeaveDuty,
						confirmReturn = autoConfirmReturn,
						port = Port
					});
					await WriteAsync(stream, 200, JsonSerializer.Serialize(state));
					return;
				}
				if (path.StartsWith("/maps", StringComparison.OrdinalIgnoreCase))
				{
					string query = QueryValue(path, "q") ?? string.Empty;
					List<string> hits = query.Length == 0 ? [] : await framework.RunOnFrameworkThread(() => SearchZones(query, 20));
					await WriteAsync(stream, 200, JsonSerializer.Serialize(new
					{
						ok = true,
						q = query,
						hits = hits
					}));
					return;
				}
				if (path.StartsWith("/flag", StringComparison.OrdinalIgnoreCase))
				{
					var (map, x, y, _, _) = ParseGotoArgs(method, path, body);
					if (map.Length == 0)
					{
						await WriteAsync(stream, 400, Json(ok: false, "map 不能为空"));
						return;
					}
					var result = await framework.RunOnFrameworkThread(() => Flag(map, x, y));
					await WriteAsync(stream, result.Ok ? 200 : 404, Json(result.Ok, result.Message, result.TerritoryId, result.MapId, x, y));
					return;
				}
				if (path.StartsWith("/goto", StringComparison.OrdinalIgnoreCase))
				{
					var (map, x, y, world, line) = ParseGotoArgs(method, path, body);
					if (map.Length == 0)
					{
						await WriteAsync(stream, 400, Json(ok: false, "map 不能为空"));
						return;
					}
					GotoResult result = await framework.RunOnFrameworkThread(() => Goto(map, x, y, world, line));
					await WriteAsync(stream, result.Ok ? 200 : 404, Json(result.Ok, result.Message));
					return;
				}
				if (path.StartsWith("/telepo", StringComparison.OrdinalIgnoreCase))
				{
					var (map, x, y, _, _) = ParseGotoArgs(method, path, body);
					if (map.Length == 0)
					{
						await WriteAsync(stream, 400, Json(ok: false, "map 不能为空"));
						return;
					}
					FlagResult result = await framework.RunOnFrameworkThread(() => TeleportNearest(map, x, y));
					await WriteAsync(stream, result.Ok ? 200 : 404, Json(result.Ok, result.Message));
					return;
				}
				if (path.StartsWith("/worldtravel", StringComparison.OrdinalIgnoreCase))
				{
					string world = ParseGotoArgs(method, path, body).world;
					FlagResult result = await framework.RunOnFrameworkThread(() => WorldTravel(world));
					await WriteAsync(stream, result.Ok ? 200 : 404, Json(result.Ok, result.Message));
					return;
				}
				if (path.StartsWith("/insc", StringComparison.OrdinalIgnoreCase))
				{
					int line = ParseGotoArgs(method, path, body).line;
					FlagResult result = await framework.RunOnFrameworkThread(() => ChangeInstance(line));
					await WriteAsync(stream, result.Ok ? 200 : 404, Json(result.Ok, result.Message));
					return;
				}
				if (path.StartsWith("/discard", StringComparison.OrdinalIgnoreCase))
				{
					DiscardResult result = await framework.RunOnFrameworkThread(DiscardTrigger);
					await WriteAsync(stream, result.Ok ? 200 : 404, Json(result.Ok, result.Message));
					return;
				}
				if (path.StartsWith("/weeEa", StringComparison.OrdinalIgnoreCase))
				{
					var result = await framework.RunOnFrameworkThread(() => QueryWeeEa(includeOwners: true));
					await WriteAsync(stream, 200, JsonSerializer.Serialize(new
					{
						ok = result.Ok, message = result.Message, territory = 0u, mapId = 0u, x = 0f, y = 0f,
						names = result.Names, weeEaCount = result.WeeEaCount, otherCompanionCount = result.OtherCount
					}));
					return;
				}
				if (path.StartsWith("/nav", StringComparison.OrdinalIgnoreCase))
				{
					var (map, x, y, world, _) = ParseGotoArgs(method, path, body);
					if (map.Length == 0)
					{
						await WriteAsync(stream, 400, Json(ok: false, "map 不能为空"));
						return;
					}
					FlagResult result = await framework.RunOnFrameworkThread(() => NavTo(map, x, y, world));
					await WriteAsync(stream, result.Ok ? 200 : 404, Json(result.Ok, result.Message));
					return;
				}
				if (path.StartsWith("/vstop", StringComparison.OrdinalIgnoreCase))
				{
					await framework.RunOnFrameworkThread(StopNav);
					await WriteAsync(stream, 200, Json(ok: true, "已发送 /vnav stop"));
					return;
				}
				bool summon = path.StartsWith("/summonauto", StringComparison.OrdinalIgnoreCase);
				if (summon || path.StartsWith("/leaveauto", StringComparison.OrdinalIgnoreCase))
				{
					var setting = QueryValue(path, "on");
					var enabled = await framework.RunOnFrameworkThread(() =>
					{
						if (summon)
						{
							if (setting != null) autoSummonMinion = ParseOn(setting);
							if (autoSummonMinion) RefreshUnlockedMinions();
						}
						else if (setting != null) autoLeaveDuty = ParseOn(setting);
						SaveAutoSettings();
						return summon ? autoSummonMinion : autoLeaveDuty;
					});
					string label = summon ? "自动召唤随从" : "独身自动退本";
					await WriteAsync(stream, 200, Json(true, label + (enabled ? "：已开启" : "：已关闭")));
					return;
				}
				if (path.StartsWith("/summon", StringComparison.OrdinalIgnoreCase))
				{
					var message = await framework.RunOnFrameworkThread(SummonForCurrentTerritory);
					await WriteAsync(stream, 200, Json(message.StartsWith("已"), message));
					return;
				}
				await WriteAsync(stream, 404, Json(ok: false, "unknown route"));
			}
			catch (OperationCanceledException) { }
			catch (EndOfStreamException) { }
			catch (Exception exception)
			{
				log.Warning(exception, "[SrankFlag] request failed");
			}
		}
	}

	private static (string map, float x, float y, string world, int line) ParseGotoArgs(string method, string path, string body)
	{
		if (method == "GET")
			return (QueryValue(path, "map") ?? "", ParseFloat(QueryValue(path, "x")), ParseFloat(QueryValue(path, "y")),
				QueryValue(path, "world") ?? "", (int)ParseFloat(QueryValue(path, "line")));

		using var json = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
		var root = json.RootElement;
		return (Str(root, "map"), Flt(root, "x"), Flt(root, "y"), Str(root, "world"), (int)Flt(root, "line"));
	}

	private static string Str(JsonElement root, string k)
	{
		if (!root.TryGetProperty(k, out var value))
		{
			return "";
		}
		if (value.ValueKind != JsonValueKind.String)
		{
			return value.ToString();
		}
		return value.GetString() ?? "";
	}

	private static float Flt(JsonElement root, string k)
	{
		if (!root.TryGetProperty(k, out var value) || value.ValueKind != JsonValueKind.Number)
		{
			return 0f;
		}
		return value.GetSingle();
	}

	private static string Json(bool ok, string message, uint territory = 0u, uint mapId = 0u, float x = 0f, float y = 0f, List<string>? names = null)
	{
		return JsonSerializer.Serialize(new
		{
			ok = ok,
			message = message,
			territory = territory,
			mapId = mapId,
			x = x,
			y = y,
			names = (names ?? new List<string>())
		});
	}

	private static float ParseFloat(string? s)
	{
		if (!float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
		{
			return 0f;
		}
		return result;
	}

	private static async Task WriteAsync(NetworkStream stream, int status, string json)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(json);
		string value = status switch
		{
			200 => "OK",
			400 => "Bad Request",
			404 => "Not Found",
			204 => "No Content",
			_ => "OK",
		};
		string s = $"HTTP/1.1 {status} {value}\r\n" + "Content-Type: application/json; charset=utf-8\r\n" + $"Content-Length: {bytes.Length}\r\n" + "Access-Control-Allow-Origin: *\r\nAccess-Control-Allow-Headers: *\r\nAccess-Control-Allow-Methods: GET,POST,OPTIONS\r\nAccess-Control-Allow-Private-Network: true\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
		await stream.WriteAsync(Encoding.ASCII.GetBytes(s));
		await stream.WriteAsync(bytes);
		await stream.FlushAsync();
	}

	private static string? QueryValue(string path, string key)
	{
		int query = path.IndexOf('?');
		if (query < 0) return null;
		foreach (string pair in path[(query + 1)..].Split('&'))
		{
			int equals = pair.IndexOf('=');
			if (equals > 0 && pair[..equals].Equals(key, StringComparison.OrdinalIgnoreCase))
				return Uri.UnescapeDataString(pair[(equals + 1)..].Replace('+', ' '));
		}
		return null;
	}
}
