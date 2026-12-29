using System;
using System.IO;

namespace StillFrame
{
    internal static partial class Checks
    {
        static void MoreRules()
        {
            var b = new Behaviour(5000);
            b.Tick(2000000, 900);
            Assert(b.Mode == Cover.Desktop,"recent input");
            b.Tick(2001000, -1);
            Assert(b.Mode == Cover.Desktop,"input query error");
            b.Observe(2002000, Connection.Disconnected);
            Assert(b.Mode == Cover.Desktop,"initial negative state is not an edge");
            Assert(!b.LastConnected.HasValue && !b.LastDisconnected.HasValue,"no fabricated history");
            b.Observe(2002001,Connection.Connected);
            b.Observe(2003500,Connection.Unknown);
            Assert(b.Remote,"grace on missing data");
            b.Observe(2018500,Connection.Unknown);
            Assert(!b.Remote && b.Mode == Cover.Desktop,"fallback without false disconnect");
            Assert(b.LastConnected.HasValue && !b.LastDisconnected.HasValue,"no disconnect from missing signal");
            b.Tick(2018590,900000);
            Assert(b.Mode == Cover.Desktop,"recovery grace");
            b.Tick(2410000,450000);
            Assert(b.Mode == Cover.Idle,"fallback still shows at idle");
            b.Pause(2410001,1800000);
            Assert(b.Mode == Cover.Desktop && b.Paused,"pause dismisses");
            b.Observe(2410002,Connection.Connected);
            b.Observe(2500002,Connection.Disconnected);
            Assert(b.Mode == Cover.Desktop,"paused disconnect");
            Assert(b.LastDisconnected.HasValue,"history while paused");
            b.Preview(2600000);
            b.Tick(3000000,1000000);
            Assert(b.Mode == Cover.Preview,"explicit preview while paused");
            b.Preview(3010000);
            Assert(b.Mode == Cover.Desktop,"second preview toggles off");
            b.Tick(4210001,9000000);
            Assert(b.Mode == Cover.Desktop && !b.Paused,"resume resets idle");
            b.Observe(4300000,Connection.Connected);
            b.Preview(4310000);
            b.Observe(4310400,Connection.Connected);
            Assert(b.Mode == Cover.Preview,"explicit preview while remote");
            b.Return(4310800);
            b.Observe(4311000,Connection.Disconnected);
            Assert(b.Mode == Cover.Disconnected,"remote ended after preview");
            b.Observe(4312000,Connection.Connected);
            Assert(b.Mode == Cover.Desktop,"quick reconnect");
            b.SetUnavailable(4412000,true);
            b.Tick(4912000,430000);
            b.Preview(4912001);
            Assert(!b.Remote && b.Mode == Cover.Desktop,"lock or suspend");
            b.SetUnavailable(4913000,false);
            b.Tick(4914000,430000);
            Assert(b.Mode == Cover.Desktop,"unlock gives fresh timer");
            b.WatchUU = false;
            b.Observe(4915000,Connection.Connected);
            b.Tick(5400000,440000);
            Assert(!b.Remote && b.Mode == Cover.Idle,"disabled remote integration");
            var gate = new MotionGate();
            gate.Arm(0,0,0,600);
            Assert(!gate.Moved(100,1000,-900),"ignore resolution change");
            Assert(!gate.Moved(700,1006,-904),"jitter");
            Assert(gate.Moved(800,1012,-900),"intentional motion");
            gate.Arm(900,-2000,0,0);
            Assert(gate.Moved(901,-2013,0),"negative monitor offsets");
        }
        static Reading At(long at)
        {
            return new Reading { Pid = 10, At = at, Udp = 1, Cpu = 0, Ops = 128, Display = false, Encoding = false };
        }
        static void SignalRules()
        {
            var f = new RemoteClassifier();
            var r = At(1000);
            Assert(f.Evaluate(r).State == Connection.Disconnected,"idle server");
            r = At(2000); r.Cpu = 10;
            Assert(f.Evaluate(r).State == Connection.Disconnected,"CPU spike");
            r = At(3000); r.HostEvent = true;
            Assert(f.Evaluate(r).State == Connection.Disconnected,"no log-only active");
            r = At(4000); r.Display = true;
            Assert(f.Evaluate(r).State == Connection.Connected,"virtual desktop");
            Assert(f.Evaluate(At(4330)).State == Connection.Disconnected,"virtual desktop retired");
            r = At(5000); r.Encoding = true;
            Assert(f.Evaluate(r).State == Connection.Connected,"encoded frames");
            Assert(f.Evaluate(At(5330)).State == Connection.Connected,"short video gap");
            Assert(f.Evaluate(At(6020)).State == Connection.Disconnected,"video ended");
            r = At(6600); r.Udp = 5; r.Ops = 1500; r.HostEvent = true;
            Assert(f.Evaluate(r).State == Connection.Connected,"software codec connection");
            r = At(7000); r.Udp = 5;
            Assert(f.Evaluate(r).State == Connection.Connected,"static frame");
            Assert(f.Evaluate(At(7450)).State == Connection.Disconnected,"socket release");
            r = At(8000); r.Cli = true;
            Assert(f.Evaluate(r).State == Connection.Disconnected,"outbound-only session is not the host");
            r = At(8200); r.Cli = true; r.HostEvent = true;
            Assert(f.Evaluate(r).State == Connection.Connected,"UU activity corroborated");
            r = At(8600); r.Invalid = true;
            Assert(f.Evaluate(r).State == Connection.Unknown,"probe failure");
            r = At(8900); r.Pid = 0;
            Assert(f.Evaluate(r).State == Connection.Disconnected,"server exit");
            r = At(9600); r.NewHost = true;
            Assert(f.Evaluate(r).State == Connection.Disconnected,"new instance");
            r = At(10000); r.Udp = 4; r.Encoding = true; r.EncoderContext = true;
            Assert(f.Evaluate(r).State == Connection.Connected,"video starts");
            r = At(400000); r.Udp = 4; r.EncoderContext = true;
            Assert(f.Evaluate(r).State == Connection.Connected,"silent video connected");
            r = At(400300); r.Cli = true;
            Assert(f.Evaluate(r).State == Connection.Disconnected,"socket release beats stale CLI");
            Assert(UuCommand.Parse("{\"success\":true,\"data\":{\"hasActiveConnections\":true,\"total\":1}}") == true,"active CLI");
            Assert(UuCommand.Parse("{\"success\":true,\"data\":{\"hasActiveConnections\":false,\"connections\":[],\"total\":0}}") == false,"idle CLI");
            Assert(UuCommand.Parse("{\"success\":false,\"error\":{\"code\":102}}") == null,"CLI offline");
            Assert(UuCommand.Parse("invalid") == null && UuCommand.Parse("{}") == null,"CLI corrupt");
            Assert(UuCommand.Parse("{\"success\":true,\"data\":{\"hasActiveConnections\":\"false\"}}") == null,"CLI schema change");
        }
        static void StorageRules()
        {
            using (var resource = new StreamReader(Pictures.Resource("LICENSE")))
            {
                var license = resource.ReadToEnd();
                Assert(license == File.ReadAllText("LICENSE"), "published license embedded");
                Assert(license.Contains("Anthropic") && license.Contains("Claude"), "license exclusions retained");
            }
            string dir = Path.GetFullPath(Path.Combine("build","checks-" + Guid.NewGuid().ToString("N")));
            Directory.CreateDirectory(dir);
            try
            {
                var store = new SettingsStore(dir);
                Assert(store.Picture.PixelWidth > 1200 && store.Values.WatchUU && store.Values.Minutes == 5,"defaults");
                string photo = Path.Combine(dir, "测试 照片.png");
                File.Copy("assets\\lake.png",photo);
                store.Select(photo);
                File.Delete(photo);
                string key = store.Values.Picture;
                Assert(store.Label == "测试 照片.png" && !String.IsNullOrEmpty(key),"image copied");
                Preferences p = store.Values.Copy();
                p.Minutes = 87; p.Fill = false; p.KeepOn = true; p.WatchUU = false;
                store.Commit(p);
                var loaded = new SettingsStore(dir);
                Assert(loaded.Values.Minutes == 87 && loaded.Values.KeepOn &&
                    !loaded.Values.WatchUU && !loaded.Values.Fill,"saved preferences");
                Assert(loaded.Values.Picture == key && loaded.Notice == null,"photo survives move");
                File.WriteAllText(photo,"unsupported photo file");
                try { loaded.Select(photo); Assert(false,"reject invalid image"); } catch (InvalidDataException) { }
                Assert(loaded.Values.Picture == key,"failed selection preserves current picture");
                File.Delete(photo);
                loaded.Select(null);
                Assert(Directory.GetFiles(dir,"photo-*.img").Length == 0,"restore default removes cached copy");
                File.WriteAllText(Path.Combine(dir,"settings.json"),"{\"Minutes\":10,\"Picture\":\"../../bad\"}");
                Assert(new SettingsStore(dir).Notice != null,"invalid cache key");
                File.WriteAllText(Path.Combine(dir,"settings.json"),"{\"Minutes\":0}");
                Assert(new SettingsStore(dir).Values.Minutes == 5,"invalid minutes fallback");
                File.WriteAllText(Path.Combine(dir,"settings.json"),"{");
                Assert(new SettingsStore(dir).Notice != null,"bad config fallback");
                Assert(LoginStart.Command.EndsWith("\" --tray"), "quoted startup");
            }
            finally
            {
                foreach (var item in Directory.GetFiles(dir)) File.Delete(item);
                Directory.Delete(dir);
            }
        }
    }
}
