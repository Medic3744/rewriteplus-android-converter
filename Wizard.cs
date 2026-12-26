using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Net;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Linq;

internal static partial class Program
{
    static Action<string> progress;
    static void Report(string format, params object[] args)
    {
        string line = string.Format(format, args);
        if (progress == null) Console.WriteLine(line);
        else progress(line);
    }

    static void Prepare()
    {
        string tools = Path.Combine(Root, "tools");
        RejectLinks(tools);
        Directory.CreateDirectory(tools);
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        const string google = "https://dl.google.com/android/repository/";
        Fetch(tools, "jdk-21.0.13.1+2", "https://github.com/adoptium/temurin21-binaries/releases/download/jdk-21.0.13.1%2B2/OpenJDK21U-jdk_x64_windows_hotspot_21.0.13.1_2.zip",
            "BBEBEA1469996B276683C9299C227B294F85C847039C82633218186A4AD4FBF2", @"bin\keytool.exe");
        Fetch(tools, "android-15", google+"build-tools_r35_windows.zip",
            "5753C679A1B90BCF6FBC9945A2CE39DFB9E74F1DF0831A1E1866AE5B594326F0","aapt2.exe");
        Fetch(tools, "android-35", google+"platform-35_r02.zip",
            "0988CACAD01B38A18A47BAC14A0695F246BC76C1B06C0EEB8EB0DC825AB0C8E0","android.jar");
        Fetch(tools, "platform-tools", google+"platform-tools_r37.0.4-win.zip",
            "03970B47FA3FA4115287C1ED1A47226BBEE4D7AF467ABF42B31DDCDBAC02722A","adb.exe");
    }

    static void Fetch(string tools, string folder, string url, string hash, string check)
    {
        string target = Path.Combine(tools, folder);
        if (File.Exists(Path.Combine(target, check))) return;
        string scratch = Path.Combine(tools, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            Report("Downloading {0} from {1} ...", folder, new Uri(url).Host);
            string archive = Path.Combine(scratch, "package.zip");
            using (var client = new WebClient()) client.DownloadFile(url, archive);
            Report("Checking and extracting {0} ...", folder);
            using (var sha = SHA256.Create())
            using (var f = File.OpenRead(archive))
                if (BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "") != hash)
                    throw new IOException("Download checksum mismatch for " + folder);
            ZipFile.ExtractToDirectory(archive, scratch);
            Require(Path.Combine(scratch, folder, check));
            Directory.Move(Path.Combine(scratch, folder), target);
        }
        finally { Directory.Delete(scratch, true); }
    }

    static string Adb(params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Root, "tools", "platform-tools", "adb.exe"),
            string.Join(" ", args.Select(Quote))) {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true };
        using (var p = Process.Start(info))
        {
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) { p.Kill(); throw new IOException("USB detection timed out. Reconnect the phone."); }
            if (p.ExitCode != 0) throw new IOException(error.Result.Trim());
            return output.Result.Trim();
        }
    }

    sealed class Wizard : Form
    {
        readonly Color ink = Color.FromArgb(27,45,66), teal = Color.FromArgb(0,107,102);
        readonly Label step = new Label(), heading = new Label(), note = new Label(), status = new Label();
        readonly TextBox path = new TextBox();
        readonly Button browse = new Button(), next = new Button(), back = new Button();
        readonly ProgressBar bar = new ProgressBar();
        readonly Timer timer = new Timer { Interval=1800 };
        int page;
        string game="", output="", serial="";
        bool busy, polling;

        void Place(Control c, int x, int y, int w, int h, string text)
        {
            c.SetBounds(x,y,w,h);
            c.Text=text;
            Controls.Add(c);
        }

        internal Wizard()
        {
            Text="Rewrite+  |  Android Converter";
            Font=new Font("Segoe UI",10);
            AutoScaleDimensions=new SizeF(96,96);
            AutoScaleMode=AutoScaleMode.Dpi;
            ClientSize=new Size(660,390);
            FormBorderStyle=FormBorderStyle.FixedDialog;
            StartPosition=FormStartPosition.CenterScreen;
            MaximizeBox=false;
            BackColor=Color.White;
            ForeColor=ink;
            Place(step,32,26,590,24,"");
            step.ForeColor=teal;
            step.Font=new Font(Font,FontStyle.Bold);
            Place(heading,30,58,610,48,"");
            heading.Font=new Font("Segoe UI",20,FontStyle.Bold);
            Place(note,33,119,590,70,"");
            Place(path,36,199,468,30,"");
            Place(browse,514,195,110,34,"Browse...");
            Place(status,33,242,590,59,"");
            status.ForeColor=teal;
            Place(bar,36,307,588,4,"");
            Place(back,36,330,120,38,"Back");
            Place(next,434,330,190,38,"Next");
            next.FlatStyle=FlatStyle.Flat;
            next.BackColor=teal;
            next.ForeColor=Color.White;
            AcceptButton=next;
            browse.Click += delegate {
                using (var picker=new FolderBrowserDialog { Description=heading.Text, ShowNewFolderButton=page==1,
                    SelectedPath=path.Text }) if (picker.ShowDialog(this)==DialogResult.OK) path.Text=picker.SelectedPath;
            };
            back.Click += delegate { if(page==0) ChooseInstall(); else ShowPage(0); };
            next.Click += async delegate { await Advance(); };
            timer.Tick += async delegate { await Detect(); };
            FormClosed += delegate { timer.Dispose(); };
            FormClosing += delegate(object s, FormClosingEventArgs e) { e.Cancel=busy; };
            progress = line => BeginInvoke(new Action(delegate { status.Text=line; }));
            try { game=DefaultGameDirectory(); } catch (DirectoryNotFoundException) {}
            ShowPage(0);
        }

        void ShowPage(int n)
        {
            page=n;
            timer.Stop();
            step.Text="REWRITE+    /    ANDROID     •     "+(n+1)+" OF 4";
            heading.Text=new[]{"Locate Rewrite+", "Choose the APK output folder", "Connect your Android device", "Rewrite+ is installed"}[n];
            note.Text=new[]{
                "Select the English Steam game folder containing GameexeEN.dat and SceneEN.pck. Your installation will stay unchanged.",
                "Choose an empty folder or enter a new path outside the game. First use downloads Java and Android SDK tools from Adoptium and Google. Allow about 14 GiB of free PC space.",
                "Enable USB debugging in Developer options. Connect one unlocked phone with a data cable and approve the debugging prompt. Allow about 10 GiB free on the phone.",
                "Open Rewrite+ on your phone and let it finish preparing the game. You can now disconnect the USB cable and turn off USB debugging."
            }[n];
            path.Visible=browse.Visible=n<2;
            path.Text=n==0?game:output;
            status.Text=n==3?"APKs saved in "+output:"";
            next.Text=new[]{"Next","Build APKs","Install via USB","Finish"}[n];
            next.Enabled=n!=2;
            back.Visible=n<2;
            back.Text=n==0?"Install existing":"Back";
            bar.Style=ProgressBarStyle.Continuous;
            bar.Value=(n+1)*25;
            if(n==2) { serial=""; status.Text="Checking USB connection..."; timer.Start(); }
        }

        void ChooseInstall()
        {
            using(var picker=new FolderBrowserDialog { Description="Select an existing signed Rewrite+ APK set" })
            {
                if(picker.ShowDialog(this)!=DialogResult.OK) return;
                output=picker.SelectedPath;
                if(!File.Exists(Path.Combine(output,"RewritePlus.apk")) || !File.Exists(Path.Combine(Root,"tools","platform-tools","adb.exe")))
                { status.Text="Choose a previous build made with this converter and its tools."; return; }
                ShowPage(2);
            }
        }

        async Task Detect()
        {
            if (polling || busy) return;
            polling=true;
            next.Enabled=false;
            try
            {
                string id=await Task.Run(()=>Adb("-d","get-serialno"));
                if (id=="" || id=="unknown") throw new IOException("Waiting for USB authorization.");
                string model=await Task.Run(()=>Adb("-s",id,"shell","getprop","ro.product.model"));
                serial=id;
                status.Text="Ready to install on "+model+"  ("+id+")";
                next.Enabled=true;
            }
            catch(Exception ex) { status.Text="Waiting for one authorized USB phone. "+ex.Message; }
            finally { polling=false; }
        }

        async Task Advance()
        {
            if (busy) return;
            try
            {
                if(page==3) { Close(); return; }
                if(page<2 && string.IsNullOrWhiteSpace(path.Text)) throw new IOException("Choose a folder first.");
                if(page==0)
                {
                    game=Path.GetFullPath(path.Text.Trim().Trim('"'));
                    foreach(string f in EngineFiles) Require(Path.Combine(game,f));
                    ShowPage(1);
                    return;
                }
                if(page==1) output=Path.GetFullPath(path.Text.Trim().Trim('"'));
                busy=true;
                timer.Stop();
                next.Enabled=back.Enabled=browse.Enabled=path.Enabled=false;
                bar.Style=ProgressBarStyle.Marquee;
                if(page==1)
                {
                    status.Text="Checking game files...";
                    await Task.Run(()=>ConvertGame(game,output));
                    ShowPage(2);
                }
                else
                {
                    status.Text="Installing the APK set. Keep the phone connected...";
                    await Task.Run(()=> {
                        if (Adb("-d","get-serialno") != serial) throw new IOException("USB device changed. Check the phone and retry.");
                        Install(output,serial);
                    });
                    ShowPage(3);
                }
            }
            catch(Exception ex)
            {
                MessageBox.Show(this,ex.Message,"Rewrite+ • Please check",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                string entered=path.Text;
                ShowPage(page);
                path.Text=entered;
            }
            finally
            {
                busy=false;
                back.Enabled=browse.Enabled=path.Enabled=true;
                next.Enabled=page!=2;
            }
        }
    }
}
