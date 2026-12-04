using System;
using System.Collections.Generic;
using Dalamud.Game.Chat;
using Dalamud.Plugin.Services;

namespace SrankFlag;

internal sealed class TriggerCounterService : IDisposable
{
    private readonly TriggerCounterStore store;
    private readonly IChatGui chat;
    private readonly Func<CounterScope?> currentScope;
    internal bool Enabled { get; set; } = true;
    internal event Action<CounterScope, TriggerCounterRule, ILogMessageEntity?, bool>? Observed;
    internal TriggerCounterService(string directory, IChatGui chat, Func<CounterScope?> currentScope, Action<string> warn)
    {
        this.chat = chat;
        this.currentScope = currentScope;
        store = new(directory, warn);
        chat.LogMessage += OnLog;
    }

    internal IReadOnlyList<CounterScope> Scopes => store.Scopes;
    internal int Get(CounterScope scope, string key) => store.Get(scope, key);
    internal bool Adjust(CounterScope scope, string key, int delta) => store.Adjust(scope, key, delta);
    internal void Reset(CounterScope scope, string? huntEn = null) => store.Reset(scope, huntEn);
    internal void Tick() => store.Tick();

    private void OnLog(ILogMessage message)
    {
        if (!Enabled) return;
        uint id = message.LogMessageId;
        if (id is not (557 or 558 or 559 or 720 or 1049 or 1050 or 1157)) return;
        if (currentScope() is not { Valid: true } scope) return;
        TriggerCounterRule? rule;
        if (id is 557 or 558 or 559)
        {
            var victim = id == 558 ? message.SourceEntity : message.TargetEntity;
            if (victim is not { IsPlayer: false }) return;
            rule = CounterRules.Match(scope.Territory, CounterEventKind.Kill, victim.ObjStrId, 1);
        }
        else
        {
            if (!message.TryGetIntParameter(0, out int encodedItem)) return;
            int quantity = 1;
            if (id != 1049 && !message.TryGetIntParameter(1, out quantity)) return;
            rule = CounterItemLog.Match(scope.Territory, id, encodedItem, quantity);
        }
        if (rule != null && store.Adjust(scope, rule.Key, 1) && id != 559)
            Observed?.Invoke(scope, rule, id == 558 ? message.TargetEntity : message.SourceEntity, id == 720);
    }

    public void Dispose()
    {
        chat.LogMessage -= OnLog;
        store.Flush();
    }
}
