using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("NVIDIA FPS Repair")]
[assembly: System.Reflection.AssemblyDescription("Local FrameView and NVIDIA Overlay recovery utility")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]
namespace NvidiaFpsRepair {
    public static class ProcessPaths {
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError=true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int id);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode, SetLastError=true)]
        static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int size);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);
        public static string Read(int id) {
            IntPtr handle=OpenProcess(0x1000,false,id);
            if(handle==IntPtr.Zero) throw new Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
            try {
                var path=new StringBuilder(32768); int size=path.Capacity;
                if(!QueryFullProcessImageName(handle,0,path,ref size)) throw new Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                return path.ToString();
            } finally { CloseHandle(handle); }
        }
    }
    public static class Safety {
        public static bool IsBlocker(string name) {
            string n = Path.GetFileName(name ?? "").ToLowerInvariant();
            if (n.EndsWith(".exe", StringComparison.Ordinal)) n = n.Substring(0, n.Length - 4);
            return n == "r5apex" || n == "r5apex_dx12" || n.StartsWith("stalker2") ||
                n.StartsWith("eaanticheat.") || n.StartsWith("easyanticheat") ||
                n == "beservice" || n == "beservice_x64" || n == "faceitservice" ||
                n == "faceitclient" || n == "vgc";
        }
        public static string[] Blockers() {
            var names = new List<string>();
            foreach (Process p in Process.GetProcesses()) {
                using (p) { try { if (IsBlocker(p.ProcessName)) names.Add(p.ProcessName); } catch { } }
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToArray();
        }
        public static void RequireClosedGames(string[] names) {
            if (names.Length != 0) throw new InvalidOperationException(
                "Сначала полностью закройте игры. Обнаружены: " + String.Join(", ", names) +
                ". Если игра уже закрыта, дождитесь завершения её античита и нажмите «Проверить».");
        }
        public static bool IsAdmin() {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        public static bool IsVerifiedOverlay(string processName, string processPath, int session, int ownSession, string expectedPath) {
            return String.Equals(processName, "NVIDIA Overlay", StringComparison.OrdinalIgnoreCase) &&
                session == ownSession && String.Equals(processPath, expectedPath, StringComparison.OrdinalIgnoreCase);
        }
    }

    public sealed class InstallPaths {
        public readonly string Root, Overlay, FrameRoot, ServiceExe, Consumer;
        public InstallPaths() {
            Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation");
            Overlay = Path.Combine(Root, "NVIDIA App", "CEF", "NVIDIA Overlay.exe");
            FrameRoot = Path.Combine(Root, "FrameViewSDK");
            ServiceExe = Path.Combine(FrameRoot, "nvfvsdksvc_x64.exe");
            Consumer = Path.Combine(FrameRoot, "bin", "PresentMon_x64.exe");
        }
        public void Validate() {
            if (!File.Exists(Overlay) || !File.Exists(ServiceExe) || !File.Exists(Consumer))
                throw new InvalidOperationException("Не найдены компоненты NVIDIA App / FrameView SDK в стандартной папке установки.");
            using (var s = new ServiceController("FvSvc")) { var status = s.Status; }
        }
    }

    // This interface keeps the service workflow testable without changing the PC.
    public interface IServiceRepairHost {
        void CheckGames();
        void CheckInstall();
        void StopService();
        void StartService();
        bool CollectorRunning();
        void RestoreIfStopped();
    }
    public static class RepairFlow {
        public static void Run(IServiceRepairHost host) {
            host.CheckGames();
            host.CheckInstall();
            bool operationStarted = false;
            try {
                operationStarted = true;
                host.StopService();
                host.CheckGames();
                host.StartService();
                if (!host.CollectorRunning()) throw new InvalidOperationException(
                    "Служба запущена, но сборщик кадров PresentMon не работает. Закройте все игры и повторите. Подробности — в журнале.");
            } finally {
                if (operationStarted) host.RestoreIfStopped();
            }
        }
    }
    public sealed class WindowsHost : IServiceRepairHost {
        readonly InstallPaths paths;
        readonly Action<string> log;
        public WindowsHost(InstallPaths paths, Action<string> log) { this.paths = paths; this.log = log; }
        public void CheckGames() { Safety.RequireClosedGames(Safety.Blockers()); }
        public void CheckInstall() { paths.Validate(); }
        public void StopService() {
            using (var s = new ServiceController("FvSvc")) {
                log("FrameView до остановки: " + s.Status);
                try {
                    if (s.Status == ServiceControllerStatus.StartPending) s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                    s.Refresh();
                    if (s.Status != ServiceControllerStatus.Stopped) {
                        if (s.Status != ServiceControllerStatus.StopPending) s.Stop();
                        s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                    }
                } catch (System.ServiceProcess.TimeoutException) {
                    throw new InvalidOperationException("FrameView не завершил остановку за 15 секунд. Перезагрузите Windows, затем повторите восстановление до запуска игры.");
                }
            }
            log("FrameView остановлен.");
        }
        public void StartService() {
            using (var s = new ServiceController("FvSvc")) {
                s.Refresh();
                if (s.Status == ServiceControllerStatus.Stopped) s.Start();
                s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
            }
            log("FrameView запущен.");
        }
        public bool CollectorRunning() {
            // A short wait also detects the immediate ETW access-denied exit seen on this PC.
            Thread.Sleep(3500);
            var ids = new List<int>();
            foreach (Process p in Process.GetProcessesByName("PresentMon_x64")) {
                using (p) {
                    try { if (String.Equals(ProcessPaths.Read(p.Id), paths.Consumer, StringComparison.OrdinalIgnoreCase)) ids.Add(p.Id); }
                    catch { }
                }
            }
            if (ids.Count == 0) return false;
            Thread.Sleep(1200);
            foreach (int id in ids) {
                try { using (Process p = Process.GetProcessById(id)) { if (!p.HasExited) { log("Сборщик кадров работает; PID " + id); return true; } } }
                catch (ArgumentException) { }
            }
            return false;
        }
        public void RestoreIfStopped() {
            try {
                using (var s = new ServiceController("FvSvc")) {
                    s.Refresh();
                    if (s.Status == ServiceControllerStatus.Stopped) { log("Возвращаю службу в рабочее состояние."); s.Start(); s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15)); }
                }
            } catch (Exception ex) { log("Восстановление службы: " + ex.Message); }
        }
    }

    public static class App {
        public static readonly string LogRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NvidiaFpsRepair", "Logs");
        public static string LogPath(string id) { return Path.Combine(LogRoot, id + ".log"); }
        public static string ResultPath(string id) { return Path.Combine(LogRoot, id + ".result"); }
        public static void WriteLog(string id, string text) {
            Directory.CreateDirectory(LogRoot);
            File.AppendAllText(LogPath(id), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine, Encoding.UTF8);
        }
        static int Helper(string id) {
            Guid guid;
            if (!Guid.TryParseExact(id, "N", out guid) || !Safety.IsAdmin()) return 2;
            Action<string> log = x => WriteLog(id, x);
            try {
                log("Начато восстановление FrameView. Реестр, политики и параметры запуска службы не изменяются.");
                RepairFlow.Run(new WindowsHost(new InstallPaths(), log));
                File.WriteAllText(ResultPath(id), "OK", Encoding.UTF8);
                return 0;
            } catch (Exception ex) {
                log("ОШИБКА: " + ex);
                try {
                    string diagnostic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NVIDIA Corporation", "FrameViewSDK", "PresentMon_Consumer.log");
                    if (File.Exists(diagnostic)) {
                        using (var stream = new FileStream(diagnostic, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                            if (stream.Length > 16384) stream.Seek(-16384, SeekOrigin.End);
                            using (var reader = new StreamReader(stream)) log("Последние записи PresentMon:\n" + reader.ReadToEnd());
                        }
                    }
                } catch (Exception readEx) { log("Не удалось прочитать журнал NVIDIA: " + readEx.Message); }
                File.WriteAllText(ResultPath(id), "ERROR\n" + ex.Message, Encoding.UTF8);
                return 1;
            }
        }
        public static void RestartOverlay(InstallPaths paths, Action<string> log) {
            Safety.RequireClosedGames(Safety.Blockers());
            int ownSession = Process.GetCurrentProcess().SessionId;
            foreach (Process p in Process.GetProcessesByName("NVIDIA Overlay")) {
                using (p) {
                    bool verified = false;
                    try { verified = Safety.IsVerifiedOverlay(p.ProcessName, ProcessPaths.Read(p.Id), p.SessionId, ownSession, paths.Overlay); }
                    catch (Exception ex) { log("Процесс оверлея пропущен: " + ex.Message); }
                    if (verified) {
                        try { log("Перезапуск оверлея; PID " + p.Id); p.Kill(); p.WaitForExit(1500); }
                        catch (InvalidOperationException) { }
                        catch (Win32Exception ex) { throw new InvalidOperationException("Не удалось завершить оверлей NVIDIA: " + ex.Message); }
                    }
                }
            }
            Thread.Sleep(2500);
            Safety.RequireClosedGames(Safety.Blockers());
            if (!OverlayRunning(paths)) {
                using (var p = Process.Start(new ProcessStartInfo(paths.Overlay) {
                    WorkingDirectory = Path.GetDirectoryName(paths.Overlay), UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden
                })) { }
            }
            Thread.Sleep(2500);
            if (!OverlayRunning(paths)) throw new InvalidOperationException("FrameView восстановлен, но оверлей не запустился. Включите NVIDIA Overlay в настройках NVIDIA App.");
            log("Оверлей NVIDIA запущен в текущем сеансе пользователя.");
        }
        static bool OverlayRunning(InstallPaths paths) {
            int session = Process.GetCurrentProcess().SessionId;
            foreach (Process p in Process.GetProcessesByName("NVIDIA Overlay")) {
                using (p) { try { if (Safety.IsVerifiedOverlay(p.ProcessName, ProcessPaths.Read(p.Id), p.SessionId, session, paths.Overlay)) return true; } catch { } }
            }
            return false;
        }
        public static int Diagnose(string output) {
            var report=new List<string>();
            try {
                report.Add("Read-only diagnostic; no services or processes are changed.");
                report.Add("Administrator: "+Safety.IsAdmin());
                var paths=new InstallPaths(); paths.Validate(); report.Add("NVIDIA installation and FvSvc found.");
                report.Add("Blockers: "+String.Join(", ",Safety.Blockers()));
                using(var s=new ServiceController("FvSvc")) report.Add("FvSvc: "+s.Status);
                foreach(Process p in Process.GetProcessesByName("PresentMon_x64")) {
                    using(p) {
                        string path=ProcessPaths.Read(p.Id); report.Add("Collector "+p.Id+": "+path);
                        if(!String.Equals(path,paths.Consumer,StringComparison.OrdinalIgnoreCase)) throw new Exception("Unexpected collector location");
                    }
                }
                report.Add("PASS"); File.WriteAllLines(output,report.ToArray(),Encoding.UTF8); return 0;
            } catch(Exception ex) {report.Add(ex.ToString());File.WriteAllLines(output,report.ToArray(),Encoding.UTF8);return 1;}
        }
        [STAThread]
        public static int Main(string[] args) {
            if (args.Length == 2 && args[0] == "--diagnose") return Diagnose(args[1]);
            if (args.Length == 2 && args[0] == "--self-test") return SelfTests.Run(args[1]);
            if (args.Length == 2 && args[0] == "--repair") return Helper(args[1]);
            if (args.Length != 0) return 2;
            if (Safety.IsAdmin()) {
                MessageBox.Show("Запустите программу обычным двойным щелчком. Права администратора она запросит сама для перезапуска службы; оверлей должен работать с обычными правами.", "NVIDIA FPS", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 2;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new RepairWindow());
            return 0;
        }
    }

    public sealed class RepairWindow : Form {
        readonly Label state = new Label(), detail = new Label();
        readonly Button repair = new Button(), check = new Button(), logs = new Button();
        readonly InstallPaths paths = new InstallPaths();
        readonly Color green = Color.FromArgb(118,185,0), ink = Color.FromArgb(233,237,231), muted = Color.FromArgb(174,181,170);
        bool busy;
        string lastId;
        public RepairWindow() {
            Text = "NVIDIA FPS — восстановление";
            Icon = new Icon(typeof(RepairWindow), "app.ico");
            Font = new Font("Segoe UI", 10F);
            BackColor = Color.FromArgb(21,24,21); ForeColor = ink;
            ClientSize = new Size(650,465); MinimumSize = new Size(650,465);
            AutoScaleMode = AutoScaleMode.Dpi; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(28), ColumnCount = 1, RowCount = 6 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
            layout.Controls.Add(new Label { Text = "Вернуть счётчик FPS", Font = new Font("Segoe UI", 21F, FontStyle.Bold), ForeColor = ink, Dock = DockStyle.Fill },0,0);
            layout.Controls.Add(new Label { Text = "Закройте все игры, затем запустите восстановление.\nНе открывайте игру до завершения операции.", ForeColor = muted, Dock = DockStyle.Fill, Padding = new Padding(0,5,0,0) },0,1);
            state.Font = new Font("Segoe UI",12F,FontStyle.Bold); state.ForeColor = green; state.Dock = DockStyle.Fill; state.Padding = new Padding(0,8,0,0);
            detail.Dock = DockStyle.Fill; detail.ForeColor = muted; detail.Padding = new Padding(0,3,0,5);
            layout.Controls.Add(state,0,2); layout.Controls.Add(detail,0,3);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(0,2,0,0) };
            StyleButton(repair, "Восстановить FPS", 225, green, Color.FromArgb(12,20,5));
            StyleButton(check, "Проверить", 140, Color.FromArgb(47,53,45), ink);
            StyleButton(logs, "Журнал", 130, Color.FromArgb(47,53,45), ink);
            buttons.Controls.Add(repair); buttons.Controls.Add(check); buttons.Controls.Add(logs); layout.Controls.Add(buttons,0,4);
            layout.Controls.Add(new Label { Text = "Для службы потребуется подтверждение Windows.\nFPS и LAT проверяйте в игре клавишами Alt+R.", ForeColor = muted, Dock = DockStyle.Fill, Font = new Font("Segoe UI",9F) },0,5);
            Controls.Add(layout);
            repair.Click += async (s,e) => await RunRepair();
            check.Click += (s,e) => Inspect();
            logs.Click += (s,e) => OpenLog();
            Shown += (s,e) => Inspect();
            FormClosing += (s,e) => { if (busy) { e.Cancel = true; MessageBox.Show(this,"Дождитесь завершения операции или закройте системный запрос Windows.",Text,MessageBoxButtons.OK,MessageBoxIcon.Information); } };
        }
        void StyleButton(Button b, string text, int width, Color back, Color fore) {
            b.Text=text; b.Size=new Size(width,43); b.BackColor=back; b.ForeColor=fore; b.FlatStyle=FlatStyle.Flat; b.FlatAppearance.BorderSize=0; b.Margin=new Padding(0,0,8,0); b.UseVisualStyleBackColor=false;
        }
        void Inspect() {
            try {
                paths.Validate();
                string[] blockers=Safety.Blockers();
                if(blockers.Length>0) { state.Text="Сначала закройте игры"; detail.Text=String.Join(", ",blockers)+"\nПосле выхода дождитесь завершения античита и нажмите «Проверить»."; repair.Enabled=false; }
                else { state.Text="Можно восстановить сбор метрик"; detail.Text="Утилита перезапустит службу FrameView и оверлей NVIDIA.\nПосле завершения запустите игру заново."; repair.Enabled=true; }
            } catch(Exception ex) { state.Text="Компоненты недоступны"; detail.Text=ex.Message; repair.Enabled=false; }
        }
        void Progress(string title, string text) { BeginInvoke((Action)(() => { state.Text=title; detail.Text=text; })); }
        async Task RunRepair() {
            try { Safety.RequireClosedGames(Safety.Blockers()); paths.Validate(); }
            catch(Exception ex) { state.Text="Проверка не пройдена"; detail.Text=ex.Message; return; }
            busy=true; repair.Enabled=false; check.Enabled=false; logs.Enabled=false;
            state.Text="Подтвердите запрос Windows"; detail.Text="Нажмите «Да» в запросе прав администратора.\nЗатем дождитесь перезапуска FrameView и оверлея.";
            lastId=Guid.NewGuid().ToString("N");
            string id=lastId;
            try {
                await Task.Run(() => {
                    App.WriteLog(id,"Утилита 1.1. Начало операции.\nWindows: "+Environment.OSVersion);
                    var start=new ProcessStartInfo(Application.ExecutablePath,"--repair "+id) { UseShellExecute=true, Verb="runas", WindowStyle=ProcessWindowStyle.Hidden };
                    using(var helper=Process.Start(start)) { helper.WaitForExit(); }
                    if(!File.Exists(App.ResultPath(id))) throw new InvalidOperationException("Помощник не вернул результат. Проверьте журнал; для UAC используйте текущую учётную запись администратора.");
                    string result=File.ReadAllText(App.ResultPath(id),Encoding.UTF8);
                    if(!result.StartsWith("OK",StringComparison.Ordinal)) throw new InvalidOperationException(result.Replace("ERROR\n",""));
                    Progress("Подключаю оверлей", "FrameView запущен. Подождите ещё несколько секунд.");
                    App.RestartOverlay(paths,x=>App.WriteLog(id,x));
                    App.WriteLog(id,"Восстановление завершено. Число FPS ещё нужно проверить в игре.");
                });
                state.Text="Готово — запускайте игру";
                detail.Text="Нажмите Alt+R в игре и проверьте число FPS.\nНа рабочем столе FPS N/A ожидаем. LAT проверяется отдельно.";
            } catch(Win32Exception ex) {
                state.Text=ex.NativeErrorCode==1223 ? "Запрос прав отменён" : "Не удалось запустить помощника";
                detail.Text=ex.NativeErrorCode==1223 ? "Перезапуск компонентов не выполнялся." : ex.Message;
                try { App.WriteLog(id,"Запуск помощника: "+ex.Message); } catch { }
            } catch(Exception ex) {
                state.Text="Восстановление не завершено"; detail.Text=ex.Message;
                try { App.WriteLog(id,"ОШИБКА КЛИЕНТА: "+ex); } catch { }
            } finally { busy=false; repair.Enabled=true; check.Enabled=true; logs.Enabled=true; }
        }
        void OpenLog() {
            try {
                if(lastId!=null && File.Exists(App.LogPath(lastId))) Process.Start(new ProcessStartInfo("notepad.exe","\""+App.LogPath(lastId)+"\"") { UseShellExecute=true });
                else if(Directory.Exists(App.LogRoot)) Process.Start(new ProcessStartInfo("explorer.exe","\""+App.LogRoot+"\"") { UseShellExecute=true });
                else MessageBox.Show(this,"Журнал появится после первого запуска восстановления.",Text,MessageBoxButtons.OK,MessageBoxIcon.Information);
            } catch(Exception ex) { MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Error); }
        }
    }

    public static class SelfTests {
        sealed class Fake : IServiceRepairHost {
            public bool blocked, lateBlock, missing, timeout, collector=true;
            public int checks, stops, starts, restores;
            public void CheckGames(){ checks++; if(blocked || (lateBlock && checks>1)) throw new InvalidOperationException("blocked"); }
            public void CheckInstall(){if(missing)throw new InvalidOperationException("missing");}
            public void StopService(){stops++;if(timeout)throw new InvalidOperationException("timeout");}
            public void StartService(){starts++;}
            public bool CollectorRunning(){return collector;}
            public void RestoreIfStopped(){restores++;}
        }
        static void Assert(bool value,string name,List<string> report){if(!value)throw new Exception("FAIL: "+name);report.Add("PASS: "+name);}
        static bool Fails(Fake f){try{RepairFlow.Run(f);return false;}catch(InvalidOperationException){return true;}}
        public static int Run(string output) {
            var report=new List<string>();
            try {
                foreach(string name in new[]{"r5apex_dx12","r5apex.exe","Stalker2-Win64-Shipping","Stalker2GDK-WinGDK-Shipping.exe","EAAntiCheat.GameService","EasyAntiCheat_EOS","vgc"}) Assert(Safety.IsBlocker(name),"blocks "+name,report);
                Assert(!Safety.IsBlocker("NVIDIA Overlay")&&!Safety.IsBlocker("PresentMon_x64")&&!Safety.IsBlocker("notepad"),"does not block NVIDIA / unrelated apps",report);
                var blocked=new Fake{blocked=true};Assert(Fails(blocked)&&blocked.stops==0&&blocked.starts==0&&blocked.restores==0,"active game prevents every service mutation",report);
                var absent=new Fake{missing=true};Assert(Fails(absent)&&absent.stops==0&&absent.restores==0,"missing installation prevents mutations",report);
                var late=new Fake{lateBlock=true};Assert(Fails(late)&&late.starts==0&&late.restores==1,"game opened during reset aborts workflow and invokes recovery",report);
                var timeout=new Fake{timeout=true};Assert(Fails(timeout)&&timeout.starts==0&&timeout.restores==1,"stop timeout aborts and invokes recovery",report);
                var noCollector=new Fake{collector=false};Assert(Fails(noCollector)&&noCollector.starts==1,"missing collector is not reported as success",report);
                var ok=new Fake();RepairFlow.Run(ok);Assert(ok.stops==1&&ok.starts==1&&ok.checks==2,"successful service workflow",report);
                string expected=@"C:\Program Files\NVIDIA Corporation\NVIDIA App\CEF\NVIDIA Overlay.exe";
                Assert(Safety.IsVerifiedOverlay("NVIDIA Overlay",expected,1,1,expected),"accepts expected overlay in current session",report);
                Assert(!Safety.IsVerifiedOverlay("NVIDIA Overlay",@"C:\Other\NVIDIA Overlay.exe",1,1,expected)&&!Safety.IsVerifiedOverlay("NVIDIA Overlay",expected,2,1,expected)&&!Safety.IsVerifiedOverlay("Game",expected,1,1,expected),"rejects unrelated path, other session, and other process",report);
                report.Add("No Windows service or NVIDIA process was changed by this self-test.");
                File.WriteAllLines(output,report.ToArray(),Encoding.UTF8);return 0;
            } catch(Exception ex){report.Add(ex.ToString());File.WriteAllLines(output,report.ToArray(),Encoding.UTF8);return 1;}
        }
    }
}



