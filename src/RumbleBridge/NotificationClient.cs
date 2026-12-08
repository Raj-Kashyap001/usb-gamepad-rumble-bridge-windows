using System.IO.Pipes;

namespace RumbleBridge;

/// <summary>
/// Fire-and-forget client to the notification agent
/// (RumbleBridge.Notifications.exe, running in the interactive session).
/// The bridge itself may run as a Windows Service (session 0), which
/// cannot show UI — so connect/disconnect events go over a named pipe
/// to the agent, which displays the toast. If the agent isn't running
/// (e.g. before logon) this silently does nothing.
/// </summary>
internal static class NotificationClient
{
    public static void Send(string kind)
    {
        // Async with retry: at boot the service connects the pad before
        // logon, i.e. before the agent exists — keep trying briefly so
        // the toast still appears once the agent comes up at logon.
        ThreadPool.QueueUserWorkItem(_ => SendWithRetry(kind));
    }

    private static void SendWithRetry(string kind)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", "RumbleBridge.Notifications", PipeDirection.Out);
                pipe.Connect(250);
                using var writer = new StreamWriter(pipe) { AutoFlush = true };
                writer.WriteLine(kind);
                return;
            }
            catch
            {
                if (attempt < 39) Thread.Sleep(500);
            }
        }
        // Agent never appeared within ~20s — notifications are best-effort.
    }
}

/// <summary>
/// Guide (Xbox/Home) button state, fed by the notification agent.
/// The physical pad has no Home button, so the agent (running in the
/// interactive session, where keyboard input is visible — a service in
/// session 0 cannot see it) watches the Right Alt key and sends
/// "1"/"0" transitions over the RumbleBridge.Guide pipe. This class
/// receives them; BridgeSession polls <see cref="Pressed"/>.
/// </summary>
internal static class GuideInput
{
    public static volatile bool Pressed;

    public static Thread StartServer()
    {
        var thread = new Thread(ServerLoop) { IsBackground = true, Name = "GuidePipe" };
        thread.Start();
        return thread;
    }

    private static bool _listenLogged;

    private static void ServerLoop()
    {
        // The agent runs as the interactive user; this server runs as
        // LocalSystem (session 0). The default pipe ACL would deny the
        // user client, so grant Everyone explicitly — anyone who can
        // write "1"/"0" to this pipe only toggles the virtual Guide button.
        while (true)
        {
            try
            {
                var sec = new System.IO.Pipes.PipeSecurity();
                sec.AddAccessRule(new System.IO.Pipes.PipeAccessRule(
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null),
                    System.IO.Pipes.PipeAccessRights.FullControl,
                    System.Security.AccessControl.AccessControlType.Allow));
                using var server = NamedPipeServerStreamAcl.Create(
                    "RumbleBridge.Guide", PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None,
                    0, 0, sec);
                if (!_listenLogged)
                {
                    _listenLogged = true;
                    Console.Error.WriteLine("rumble_bridge: guide pipe listening (RightAlt feed from agent)");
                }
                server.WaitForConnection();
                using var reader = new StreamReader(server);
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    bool now = line.Trim() == "1";
                    if (now != Pressed)
                    {
                        Pressed = now;
                        Console.Error.WriteLine($"rumble_bridge: guide button (RightAlt) = {now}");
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"rumble_bridge: guide pipe error: {ex.Message}");
                Thread.Sleep(500);
            }
        }
    }
}
