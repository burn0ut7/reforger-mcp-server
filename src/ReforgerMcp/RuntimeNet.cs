using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
namespace ReforgerMcp;

internal static class RuntimeNet
{
    // Verify the configured IPv4 listener belongs to the selected Workbench process.
    // No port discovery, remote host selection, or transport fallback.
    [DllImport("iphlpapi.dll")] private static extern uint GetExtendedTcpTable(nint table, ref int size, bool order, int family, int tableClass, uint reserved);
    internal static void VerifyListener(int port, int pid) => CheckListener(port, pid, false);
    internal static void VerifyPortAvailableOrOwned(int port, int pid) => CheckListener(port, pid, true);
    private static void CheckListener(int port, int pid, bool allowAbsent)
    {
        int size = 0;
        var error = GetExtendedTcpTable(0, ref size, false, 2, 3, 0); // OWNER_PID_LISTENER
        if (error != 122) throw new Win32Exception((int)error);
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            error = GetExtendedTcpTable(memory, ref size, false, 2, 3, 0);
            if (error != 0) throw new Win32Exception((int)error);
            var count = Marshal.ReadInt32(memory);
            if (count < 0 || count > (size - 4) / 24) throw new InvalidDataException("Invalid listener table.");
            var owners = new List<int>();
            for (var i = 0; i < count; i++)
            {
                var row = memory + 4 + i * 24;
                var address = unchecked((uint)Marshal.ReadInt32(row, 4));
                var localPort = ((Marshal.ReadByte(row, 8) << 8) | Marshal.ReadByte(row, 9));
                if (localPort == port && (allowAbsent || address == 0 || address == 0x0100007f)) owners.Add(Marshal.ReadInt32(row, 20));
            }
            if (allowAbsent && owners.Count == 0) return;
            if (owners.Count != 1 || owners[0] != pid) throw new InvalidOperationException(
                $"Configured runtime port {port} is not a unique IPv4 listener owned by Workbench PID {pid}. Observed owners: [{string.Join(", ", owners)}].");
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    internal static JsonElement Call(int port, object request, int seconds = 15) =>
        CallAsync(port, request, seconds, 65536, CancellationToken.None).GetAwaiter().GetResult();

    internal static async Task<JsonElement> CallAsync(int port, object request, int seconds, int maxResponseBytes, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        bool dispatched = false;
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, port, deadline.Token).ConfigureAwait(false);
            using var stream = client.GetStream();
            using var message = new MemoryStream();
            using (var writer = new BinaryWriter(message, Encoding.UTF8, true))
            {
                writer.Write(1);
                foreach (var value in new[] { "ReforgerMcp", "JsonRPC", JsonSerializer.Serialize(request) })
                { var bytes = Encoding.UTF8.GetBytes(value); writer.Write(bytes.Length); writer.Write(bytes); }
            }
            dispatched = true;
            await stream.WriteAsync(message.ToArray(), deadline.Token).ConfigureAwait(false);
            async Task<string> Read()
            {
                var sizeBytes = new byte[4];
                await stream.ReadExactlyAsync(sizeBytes, deadline.Token).ConfigureAwait(false);
                var size = BinaryPrimitives.ReadInt32LittleEndian(sizeBytes);
                if (size < 0 || size > maxResponseBytes) throw new InvalidDataException($"Runtime response exceeds {maxResponseBytes} bytes.");
                var bytes = new byte[size];
                await stream.ReadExactlyAsync(bytes, deadline.Token).ConfigureAwait(false);
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            var code = await Read().ConfigureAwait(false);
            var payload = await Read().ConfigureAwait(false);
            if (code != "Ok") throw new InvalidOperationException("Runtime adapter rejected request: " + code);
            using var parsed = JsonDocument.Parse(payload);
            return parsed.RootElement.Clone();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            throw new InvalidOperationException(dispatched
                ? "Runtime request outcome unknown or rejected after dispatch; inspect logs before any further call. No automatic retry. " + ex.Message
                : "Runtime unavailable before dispatch. " + ex.Message, ex);
        }
    }
}

