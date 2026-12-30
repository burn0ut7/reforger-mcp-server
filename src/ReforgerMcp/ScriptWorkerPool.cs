using System.Diagnostics;

namespace ReforgerMcp;

internal sealed class ScriptCheckException(string state, string message) : Exception(message)
{
    internal string State => state;
}

internal sealed record ScriptWorkerInfo(string? WorkerId, string ProjectPath, string Kind, bool Busy, int IdleSeconds,
    string? Revision, ScriptMemory? Memory);
internal sealed record ScriptWorkerStatus(int LimitPerKind, int IdleSeconds, long WorkingSetBytes, long PrivateBytes,
    ulong? AvailablePhysicalBytes, ulong? AvailableCommitBytes, ScriptWorkerInfo[] Workers);

// Only bookkeeping runs under gate. Each checkout has separate full and preview leases.
// Different checkout paths with the same project GUID intentionally get separate workers.
internal sealed class ScriptWorkerPool(Configuration configuration)
{
    private const int Limit = 8;
    private const int Idle = 300;
    private readonly object gate = new();
    private readonly Dictionary<string, Slot> slots = new(StringComparer.OrdinalIgnoreCase);
    private bool stopping;

    internal sealed class Slot(string key, string projectPath, bool preview)
    {
        internal readonly string Key = key, ProjectPath = projectPath;
        internal readonly bool Preview = preview;
        internal ScriptWorker? Worker;
        internal TaskCompletionSource? Busy;
        internal long Last = Stopwatch.GetTimestamp();
        internal int IdleSeconds => Busy is null ? (int)Stopwatch.GetElapsedTime(Last).TotalSeconds : 0;
        internal bool Starting;
    }

    internal sealed class Lease(ScriptWorkerPool pool, Slot slot) : IDisposable
    {
        internal ScriptWorker? Worker => slot.Worker;
        private bool discard, disposed;
        internal void Discard() => discard = true;

        internal async Task<ScriptWorker> Ensure(ScriptSnapshot snapshot, CancellationToken token, string? onceConfiguration = null)
        {
            if (onceConfiguration is null && Worker is { Alive: true, OneShot: false } current && current.Snapshot.Shape == snapshot.Shape &&
                (!slot.Preview || current.Snapshot.Revision == snapshot.Revision)) return current;
            pool.Retire(slot);
            pool.Reserve(slot);
            discard = true;
            var worker = new ScriptWorker(pool.Config, snapshot, slot.Preview, onceConfiguration);
            lock (pool.gate) slot.Worker = worker;
            await worker.Start(token);
            // The command-line worker returns from Start immediately. Keep its reservation
            // until it exits so simultaneous cold requests cannot overbook memory.
            if (!worker.OneShot) lock (pool.gate) slot.Starting = false;
            discard = worker.OneShot;
            return worker;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { if (discard) pool.Retire(slot); }
            finally { pool.Return(slot); }
        }
    }

    private Configuration Config => configuration;

    internal Lease? Rent(ScriptInput input, bool preview, bool existingOnly = false)
    {
        string key = (preview ? "preview|" : "full|") + input.Key;
        lock (gate)
        {
            if (stopping) throw new ScriptCheckException("unavailable", "Script checking is shutting down.");
            if (!slots.TryGetValue(key, out var slot))
            {
                if (existingOnly) return null;
                if (slots.Values.Count(s => s.Preview == preview) >= Limit)
                    throw new ScriptCheckException("capacity", $"All {Limit} workers of this kind are reserved. Release an idle worker or let it expire.");
                slot = new(key, input.ProjectPath, preview);
                slots.Add(key, slot);
            }
            if (slot.Busy is not null)
                throw new ScriptCheckException("busy", $"This {(preview ? "preview" : "full")} worker is in use. Nothing was queued.");
            slot.Busy = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return new(this, slot);
        }
    }

    private void Reserve(Slot slot)
    {
        lock (gate)
        {
            if (stopping) throw new ScriptCheckException("unavailable", "Script checking is shutting down.");
            var memory = TestServer.AvailableMemory();
            if (memory is null) throw new ScriptCheckException("unavailable", "Cannot verify available RAM and commit.");
            // The OS already subtracted memory in use. Reserve only the rest of each active
            // worker's expected peak plus 2 GiB for the user, even during concurrent starts.
            ulong physical = 2048, commit = 2048;
            foreach (var item in slots.Values.Where(s => s.Starting || s == slot || (s.Busy is not null && s.Worker is not null)))
            {
                var growth = RemainingPeak(item.Preview, ReadMemory(item.Worker));
                physical += growth.Physical;
                commit += growth.Commit;
            }
            if (memory.Value.Physical >> 20 < physical || memory.Value.Commit >> 20 < commit)
                throw new ScriptCheckException("capacity", $"Need {physical} MiB available RAM and {commit} MiB available commit for current starts and headroom. Available RAM {memory.Value.Physical >> 20} MiB, commit {memory.Value.Commit >> 20} MiB. No work queued.");
            slot.Starting = true;
        }
    }

    private static ScriptMemory? ReadMemory(ScriptWorker? worker)
    {
        try { return worker?.Memory(); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    internal static (ulong Physical, ulong Commit) RemainingPeak(bool preview, ScriptMemory? current)
    {
        static ulong Remaining(int peak, long? used) => (ulong)Math.Max(0L, peak - ((used ?? 0L) >> 20));
        return (Remaining(preview ? 704 : 1152, current?.WorkingSetBytes), Remaining(preview ? 896 : 1664, current?.PrivateBytes));
    }

    private void Retire(Slot slot)
    {
        ScriptWorker? worker;
        lock (gate) { worker = slot.Worker; slot.Worker = null; }
        worker?.Dispose();
    }

    private void Return(Slot slot)
    {
        lock (gate)
        {
            slot.Last = Stopwatch.GetTimestamp();
            slot.Starting = false;
            slot.Busy!.TrySetResult();
            slot.Busy = null;
            if (slot.Worker is null) slots.Remove(slot.Key);
        }
    }

    internal ScriptWorkerStatus Status()
    {
        lock (gate)
        {
            var workers = slots.Values.Select(slot =>
            {
                var w = slot.Worker;
                var memory = ReadMemory(w);
                return new ScriptWorkerInfo(w?.Id, slot.ProjectPath, slot.Preview ? "preview" : "full",
                    slot.Busy is not null, slot.IdleSeconds, w?.Snapshot.Revision, memory);
            }).ToArray();
            var available = TestServer.AvailableMemory();
            return new(Limit, Idle, workers.Sum(x => x.Memory?.WorkingSetBytes ?? 0),
                workers.Sum(x => x.Memory?.PrivateBytes ?? 0), available?.Physical, available?.Commit, workers);
        }
    }

    internal string Release(string id)
    {
        Slot? slot;
        lock (gate)
        {
            slot = slots.Values.FirstOrDefault(s => s.Worker?.Id == id);
            if (slot is null) return "not_found";
            if (slot.Busy is not null) return "busy";
            slot.Busy = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try { Retire(slot); return "released"; }
        finally { Return(slot); }
    }

    internal void Reap(bool all = false)
    {
        Slot[] expired;
        var pressure = TestServer.AvailableMemory() is { } memory && Math.Min(memory.Physical, memory.Commit) < 2UL * 1024 * 1024 * 1024;
        lock (gate)
        {
            expired = [.. slots.Values.Where(s => s.Busy is null && (all || s.IdleSeconds >= (pressure ? 30 : Idle) || s.Worker is not { Alive: true }))];
            foreach (var slot in expired) slot.Busy = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        foreach (var slot in expired)
        {
            try { Retire(slot); }
            catch (Exception e) { Console.Error.WriteLine("Compiler worker cleanup failed: " + e.Message); }
            finally { Return(slot); }
        }
    }

    internal async Task Stop()
    {
        Task[] busy;
        lock (gate) { stopping = true; busy = [.. slots.Values.Where(s => s.Busy is not null).Select(s => s.Busy!.Task)]; }
        await Task.WhenAll(busy);
        Reap(all: true);
    }
}
