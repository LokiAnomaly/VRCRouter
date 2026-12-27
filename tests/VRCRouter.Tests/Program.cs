using System.Net;
using System.Net.Sockets;
using VRCRouter;

// Dependency-free test runner. Exit code 1 on any failure.
int passed = 0, failed = 0;
async Task Test(string name, Func<Task> body)
{
    try { await body(); passed++; Console.WriteLine($"PASS  {name}"); }
    catch (Exception e) { failed++; Console.WriteLine($"FAIL  {name}: {e.Message}"); }
}
void Eq<T>(T expected, T actual, string what = "") { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what} expected <{expected}> but was <{actual}>"); }
void True(bool condition, string what) { if (!condition) throw new Exception(what); }
string Folder() => Directory.CreateTempSubdirectory().FullName;

await Test("Reads files written by the original VRCRouter and keeps their keys", () =>
{
    var dir = Folder();
    File.WriteAllText(Path.Combine(dir, "vrcrouter.json"),
        "{\"version\":1,\"receive_address\":\"127.0.0.1\",\"receive_port\":9001,\"wait_for_vrchat\":false,\"config_first_launch\":false}");
    Directory.CreateDirectory(Path.Combine(dir, "routes"));
    File.WriteAllText(Path.Combine(dir, "routes", "Face.json"),
        "{ \"version\": 1, \"enabled\": true, \"routing_enabled\": true, \"output-address\": \"127.0.0.1\", \"output-port\": 9023, \"autostart-path\": \"a.exe\",\r\n \"autostart-args\": \"--x={output-address}:{output-port} {other}\", \"autoclose-executable-name\": \"a.exe\"\r\n }");
    var c = new RouterController(dir);
    Eq(false, c.Config.WaitForVRChat); Eq(0, c.Problems.Count);
    var r = c.Routes.Single();
    Eq("Face", r.Name); Eq(9023, r.OutputPort); Eq("--x=127.0.0.1:9023 {other}", r.FormatArgs());
    var copy = r.Clone(); copy.Name = "Face 2"; new RouteStore(Path.Combine(dir, "routes")).Save(copy);
    var text = File.ReadAllText(Path.Combine(dir, "routes", "Face 2.json"));
    foreach (var key in new[] { "version", "enabled", "routing_enabled", "output-address", "output-port", "autostart-path", "autostart-args", "autoclose-executable-name" })
        True(text.Contains($"\"{key}\""), "missing " + key);
    return Task.CompletedTask;
});

await Test("Damaged and newer files are reported and left alone", () =>
{
    var dir = Folder();
    Directory.CreateDirectory(Path.Combine(dir, "routes"));
    var bad = Path.Combine(dir, "routes", "Bad.json");
    File.WriteAllText(bad, "{oops");
    File.WriteAllText(Path.Combine(dir, "vrcrouter.json"), "{\"version\":9}");
    var c = new RouterController(dir);
    Eq(2, c.Problems.Count); Eq(0, c.Routes.Count);
    Eq("Bad 2", c.Add(new Route { Name = "Bad" }).Name, "does not overwrite");
    Eq("{oops", File.ReadAllText(bad));
    return Task.CompletedTask;
});

await Test("Names, ports, loops and warnings", () =>
{
    var dir = Folder();
    var c = new RouterController(dir);
    var a = c.Add(new Route { Name = "A" });
    var b = c.Add(new Route { Name = "B" });
    Eq(9002, a.OutputPort); Eq(9003, b.OutputPort, "next free port");
    var e = b.Clone(); e.Name = "a";
    True(c.Update(b, e).Count > 0, "duplicate name");
    e = b.Clone(); e.Name = "../x";
    True(c.Update(b, e).Count > 0, "path characters");
    e = b.Clone(); e.OutputPort = 9001;
    True(c.Update(b, e).Count > 0, "loop rejected");
    e = b.Clone(); e.OutputPort = 9002; e.Name = "C";
    Eq(0, c.Update(b, e).Count, "duplicate port is only a warning");
    True(e.Warnings(c.Routes).Count == 1, "warned");
    True(File.Exists(Path.Combine(dir, "routes", "C.json")) && !File.Exists(Path.Combine(dir, "routes", "B.json")), "renamed");
    c.Delete(e); Eq(1, c.Routes.Count);
    True(AppLauncher.IsProtected("explorer"), "explorer is never closed");
    return Task.CompletedTask;
});

static async Task<string?> Receive(UdpClient client, int milliseconds)
{
    using var cancel = new CancellationTokenSource(milliseconds);
    try { return System.Text.Encoding.ASCII.GetString((await client.ReceiveAsync(cancel.Token)).Buffer); }
    catch (OperationCanceledException) { return null; }
}

await Test("Forwards to every enabled route, applies edits live", async () =>
{
    var c = new RouterController(Folder());
    await c.ApplyAsync(new RouterConfig { ReceivePort = 29001, WaitForVRChat = false });
    using var one = new UdpClient(new IPEndPoint(IPAddress.Loopback, 29002));
    using var two = new UdpClient(new IPEndPoint(IPAddress.Loopback, 29003));
    var a = c.Add(new Route { Name = "A", OutputPort = 29002 });
    c.Add(new Route { Name = "B", OutputPort = 29003 });
    await c.StartAsync();
    Eq(RouterState.Running, c.State);
    using var vrchat = new UdpClient();
    void Send(string s) { var bytes = System.Text.Encoding.ASCII.GetBytes(s); vrchat.Send(bytes, bytes.Length, new IPEndPoint(IPAddress.Loopback, 29001)); }
    Send("hello");
    Eq("hello", await Receive(one, 2000)); Eq("hello", await Receive(two, 2000));
    Send(new string('x', 9000));
    Eq(9000, (await Receive(one, 2000))!.Length, "large packet"); await Receive(two, 2000);
    var edited = a.Clone(); edited.Enabled = false;
    c.Update(a, edited);
    Send("again");
    Eq("again", await Receive(two, 2000)); Eq<string?>(null, await Receive(one, 300), "disabled");
    Eq(3L, c.Forwarder!.PacketsReceived);
    c.Stop(); Eq(RouterState.Stopped, c.State);
});

await Test("Busy port is reported and can be retried", async () =>
{
    var c = new RouterController(Folder());
    await c.ApplyAsync(new RouterConfig { ReceivePort = 29011, WaitForVRChat = false });
    using (new UdpClient(new IPEndPoint(IPAddress.Loopback, 29011)))
    {
        await c.StartAsync();
        Eq(RouterState.Failed, c.State);
    }
    await c.StartAsync();
    Eq(RouterState.Running, c.State);
    c.Shutdown();
});

await Test("Waits for VRChat, and can be told not to", async () =>
{
    var running = false;
    var c = new RouterController(Folder(), () => running);
    await c.ApplyAsync(new RouterConfig { ReceivePort = 29021 });
    var start = c.StartAsync();
    await Task.Delay(100); Eq(RouterState.WaitingForVRChat, c.State);
    running = true; await start; Eq(RouterState.Running, c.State);
    running = false;
    var waiting = c.StartAsync();
    await c.StartAsync(skipWait: true); await waiting;
    Eq(RouterState.Running, c.State, "start now");
    c.Shutdown();
});

await Test("Started by the watcher: exits after VRChat is gone for a while", () =>
{
    var start = DateTimeOffset.UnixEpoch;
    var exit = new ExitWithVRChat(start);
    True(!exit.ShouldExit(true, start.AddMinutes(5)), "running");
    True(!exit.ShouldExit(false, start.AddMinutes(5).AddSeconds(14)), "short gap");
    True(!exit.ShouldExit(true, start.AddMinutes(5).AddSeconds(14)), "came back");
    True(exit.ShouldExit(false, start.AddMinutes(5).AddSeconds(30)), "gone");
    return Task.CompletedTask;
});

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
