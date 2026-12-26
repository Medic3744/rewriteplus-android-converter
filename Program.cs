using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

internal static partial class Program
{
    private const string PackageName = "local.rewriteplus.player";
    private const long SplitLimit = 1400L * 1024 * 1024;
    private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly string[] AssetDirs = { "bgm", "dat", "g00", "koe", "mov", "wav" };
    private static readonly string[] EngineFiles = { "GameexeEN.dat", "SceneEN.pck" };

    private sealed class Asset
    {
        public FileInfo File;
        public string RelativePath;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                System.Windows.Forms.Application.EnableVisualStyles();
                System.Windows.Forms.Application.Run(new Wizard());
                return 0;
            }
            string command = args.Length == 0 ? "convert" : args[0];
            if (command == "convert" && args.Length <= 3)
            {
                ConvertGame(args.Length >= 2 ? args[1] : DefaultGameDirectory(),
                    args.Length == 3 ? args[2] : Path.Combine(Root, "RewritePlus-Android"));
                return 0;
            }

            if (command == "install" && args.Length <= 3)
            {
                Install(args.Length >= 2 ? args[1] : Path.Combine(Root, "RewritePlus-Android"),
                    args.Length == 3 ? args[2] : null);
                return 0;
            }

            Report("RewritePlusConverter.exe convert [Steam directory] [new output directory]");
            Report("RewritePlusConverter.exe install [output directory] [ADB serial]");
            return command == "--help" || command == "-h" ? 0 : 2;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("Conversion tool: " + error.Message);
            return 1;
        }
    }

    private static string DefaultGameDirectory()
    {
        string configured = Environment.GetEnvironmentVariable("REWRITEPLUS_STEAM_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;
        string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Steam", "steamapps", "common", "Rewrite+");
        if (Directory.Exists(standard))
            return standard;
        throw new DirectoryNotFoundException("Pass your Rewrite+ Steam directory as the first argument after convert.");
    }

    private static void ConvertGame(string source, string destination)
    {
        source = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
        destination = Path.GetFullPath(destination);
        if (destination == Path.GetPathRoot(destination)) throw new IOException("Select a subfolder for the APKs.");
        destination = destination.TrimEnd(Path.DirectorySeparatorChar);
        if (IsInside(destination, source) || IsInside(Root, source))
            throw new IOException("Keep the converter and output outside the Steam game directory.");
        RejectLinks(destination);
        RejectLinks(Root);
        if ((Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any()) || File.Exists(destination))
            throw new IOException("Choose an empty or new folder: " + destination);

        List<Asset> files = DiscoverAssets(source);
        List<List<Asset>> parts = GroupAssets(files);
        long totalBytes = files.Sum(asset => asset.File.Length);
        Report("Found {0:N0} game files ({1:F2} GiB) for {2} asset APKs.", files.Count,
            totalBytes / (1024.0 * 1024 * 1024), parts.Count);

        string tools = Path.Combine(Root, "tools");
        Prepare();
        string androidJar = Require(Path.Combine(tools, "android-35", "android.jar"));
        string sdk = Directory.GetDirectories(tools)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "zipalign.exe")));
        string jdk = Directory.GetDirectories(tools)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "bin", "keytool.exe")));
        if (sdk == null || jdk == null)
            throw new IOException("Keep the Android Build Tools and Java toolchain beside the converter.");

        string java = Require(Path.Combine(jdk, "bin", "java.exe"));
        string jar = Require(Path.Combine(jdk, "bin", "jar.exe"));
        string keytool = Require(Path.Combine(jdk, "bin", "keytool.exe"));
        string signer = Require(Path.Combine(sdk, "lib", "apksigner.jar"));
        string aapt = Require(Path.Combine(sdk, "aapt2.exe"));
        string zipalign = Require(Path.Combine(sdk, "zipalign.exe"));

        string signingDirectory = Path.Combine(Root, "signing");
        RejectLinks(signingDirectory);
        string password = EnsureSigningKey(signingDirectory, keytool);
        string keystore = Path.Combine(signingDirectory, "rewriteplus.p12");

        string temp = destination + ".building-" + Guid.NewGuid().ToString("N");
        string setId = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        try
        {
            byte[] buffer = new byte[1024 * 1024];
            string dataId;
            using (SHA256 hash = SHA256.Create())
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    string split = "payload" + (i + 1).ToString("D2", CultureInfo.InvariantCulture);
                    Report("Building asset APK {0} of {1} ({2:F2} GiB).", i + 1, parts.Count,
                        parts[i].Sum(asset => asset.File.Length) / (1024.0 * 1024 * 1024));
                    string manifest = Path.Combine(temp, "AndroidManifest.xml");
                    string template = Path.Combine(temp, "split-template.apk");
                    File.WriteAllText(manifest, BuildSplitManifest(split), Utf8);
                    Run(aapt, null, "link", "-I", androidJar, "--manifest", manifest, "-o", template);

                    string unsigned = Path.Combine(temp, "unsigned.apk");
                    using (ZipArchive output = ZipFile.Open(unsigned, ZipArchiveMode.Create))
                    {
                        CopyTemplate(template, output);
                        WriteProperties(output, "assets/rewrite/set.properties", "set=" + setId + "\npart=" +
                            (i + 1).ToString(CultureInfo.InvariantCulture) + "\n");
                        var index = new StringBuilder();
                        string pack = Path.Combine(temp, "assets", "rewrite", split + ".bin");
                        Directory.CreateDirectory(Path.GetDirectoryName(pack));
                        using (Stream data = File.Create(pack))
                        {
                            foreach (Asset asset in parts[i])
                            {
                                index.Append(asset.File.Length.ToString(CultureInfo.InvariantCulture)).Append('\t')
                                    .Append(Convert.ToBase64String(Utf8.GetBytes(asset.RelativePath))).Append('\n');
                                AddAsset(data, asset, hash, buffer);
                            }
                        }
                        WriteProperties(output,"assets/rewrite/index.tsv",index.ToString());
                    }
                    Run(jar, null, "-J-Djava.io.tmpdir=" + temp, "--update", "--file", unsigned,
                        "--no-compress", "--no-manifest", "-C", temp, "assets/rewrite/" + split + ".bin");
                    File.Delete(Path.Combine(temp,"assets","rewrite",split+".bin"));
                    FinishApk(unsigned, Path.Combine(temp, "split_" + split + ".apk"),
                        java, jar, signer, zipalign, keystore, password);
                    File.Delete(manifest);
                    File.Delete(template);
                }

                hash.TransformFinalBlock(new byte[0], 0, 0);
                dataId = BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
            }

            Report("Building the touchscreen player APK.");
            string baseTemplate = Path.Combine(temp, "player.template");
            using (var resource = typeof(Program).Assembly.GetManifestResourceStream("player.apk"))
            using (var file = File.Create(baseTemplate)) resource.CopyTo(file);
            string baseUnsigned = Path.Combine(temp, "unsigned.apk");
            using (ZipArchive output = ZipFile.Open(baseUnsigned, ZipArchiveMode.Create))
            {
                string icon = Path.Combine(source,"Rewrite_Plus.ico");
                if (!File.Exists(icon)) CopyTemplate(baseTemplate,output);
                else
                {
                    CopyTemplate(baseTemplate, output, true);
                    CopyTemplate(IconResources(icon, temp, aapt, androidJar), output);
                }
                string contents = string.Format(CultureInfo.InvariantCulture,
                    "format=2\nid={0}\nsplits={1}\nfiles={2}\nbytes={3}\nset={4}\n",
                    dataId, parts.Count, files.Count, totalBytes, setId);
                WriteProperties(output, "assets/rewrite/payload.properties", contents);
            }
            FinishApk(baseUnsigned, Path.Combine(temp, "RewritePlus.apk"),
                java, jar, signer, zipalign, keystore, password);

            File.Delete(baseTemplate);
            foreach (string folder in new[]{"assets","res","launcher"})
            {
                string dir=Path.Combine(temp,folder);
                if(Directory.Exists(dir)) Directory.Delete(dir,true);
            }
            if (Directory.Exists(destination))
            {
                RejectLinks(destination);
                if (Directory.EnumerateFileSystemEntries(destination).Any()) throw new IOException("Output folder is no longer empty.");
                foreach (string file in Directory.GetFiles(temp)) File.Move(file, Path.Combine(destination, Path.GetFileName(file)));
            }
            else Directory.Move(temp, destination);
            Report("Saved the signed APK set in {0}", destination);
            if (progress == null) Report("Install all APKs together: RewritePlusConverter.exe install {0}", Quote(destination));
        }
        finally
        {
            if (Directory.Exists(temp) && IsInside(temp, Path.GetDirectoryName(destination)) &&
                Path.GetFileName(temp).StartsWith(Path.GetFileName(destination) + ".building-", StringComparison.Ordinal))
                Directory.Delete(temp, true);
        }
    }

    private static List<Asset> DiscoverAssets(string source)
    {
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException(source);
        RejectLinks(source);

        string config = Require(Path.Combine(source, EngineFiles[0]));
        string scene = Require(Path.Combine(source, EngineFiles[1]));
        RejectLinks(config);
        RejectLinks(scene);
        using (var configReader = new BinaryReader(File.OpenRead(config)))
        using (var sceneReader = new BinaryReader(File.OpenRead(scene)))
        {
            int configFormat = configReader.ReadInt32();
            int configMode = configReader.ReadInt32();
            int sceneHeader = sceneReader.ReadInt32();
            sceneReader.BaseStream.Position = 84;
            int sceneMode = sceneReader.ReadInt32();
            if (configFormat != 0 || configMode != 0 || sceneHeader != 92 || sceneMode != 0)
                throw new InvalidDataException("This converter supports the unkeyed English Rewrite+ Steam archives.");
        }

        var assets = new List<Asset>
        {
            new Asset { File = new FileInfo(config), RelativePath = "Gameexe.dat" },
            new Asset { File = new FileInfo(scene), RelativePath = "Scene.pck" }
        };
        foreach (string name in new[] { "License.txt", "Rewrite_Plus.ico" })
        {
            string path = Path.Combine(source, name);
            if (File.Exists(path))
            {
                RejectLinks(path);
                assets.Add(new Asset { File = new FileInfo(path), RelativePath = name });
            }
        }
        foreach (string name in AssetDirs)
            AddDirectory(source, new DirectoryInfo(Path.Combine(source, name)), assets);
        return assets.OrderBy(asset => asset.RelativePath, StringComparer.Ordinal).ToList();
    }

    private static void AddDirectory(string source, DirectoryInfo directory, List<Asset> assets)
    {
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked game directory: " + directory.FullName);
        foreach (FileInfo file in directory.EnumerateFiles())
        {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked game file: " + file.FullName);
            assets.Add(new Asset
            {
                File = file,
                RelativePath = file.FullName.Substring(source.Length + 1).Replace('\\', '/')
            });
        }
        foreach (DirectoryInfo child in directory.EnumerateDirectories())
            AddDirectory(source, child, assets);
    }

    private static List<List<Asset>> GroupAssets(List<Asset> files)
    {
        var result = new List<List<Asset>>();
        var part = new List<Asset>();
        long used = 0;
        foreach (Asset asset in files)
        {
            long length = asset.File.Length;
            if (length > SplitLimit)
                throw new InvalidDataException("Asset exceeds the APK split size: " + asset.RelativePath);
            if (part.Count > 0 && used + length > SplitLimit)
            {
                result.Add(part);
                part = new List<Asset>();
                used = 0;
            }
            part.Add(asset);
            used += length;
        }
        result.Add(part);
        return result;
    }

    private static string BuildSplitManifest(string split)
    {
        return "<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\" " +
            "package=\"" + PackageName + "\" split=\"" + split + "\" android:isFeatureSplit=\"true\" android:versionCode=\"2\">" +
            "<uses-sdk android:minSdkVersion=\"28\" android:targetSdkVersion=\"35\" />" +
            "<application android:hasCode=\"false\" /></manifest>";
    }

    private static string IconResources(string icon, string temp, string aapt, string androidJar)
    {
        string res = Path.Combine(temp, "res");
        string work = Path.Combine(temp, "launcher");
        Directory.CreateDirectory(work);
        using (var original = new System.Drawing.Icon(icon,256,256))
        using (var image = original.ToBitmap())
        {
            string[] densities={"mdpi","hdpi","xhdpi","xxhdpi","xxxhdpi"};
            int[] sizes={48,72,96,144,192};
            for (int i=0;i<sizes.Length;i++)
            {
                string folder = Path.Combine(res,"mipmap-"+densities[i]);
                Directory.CreateDirectory(folder);
                using (var bitmap = new System.Drawing.Bitmap(sizes[i],sizes[i]))
                using (var g = System.Drawing.Graphics.FromImage(bitmap))
                {
                    g.InterpolationMode=System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(image,0,0,sizes[i],sizes[i]);
                    bitmap.Save(Path.Combine(folder,"rewrite.png"),System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }
        string xml=Path.Combine(work,"AndroidManifest.xml");
        using(var input=new StreamReader(typeof(Program).Assembly.GetManifestResourceStream("player.xml")))
            File.WriteAllText(xml,input.ReadToEnd().Replace("<application ","<application android:icon=\"@mipmap/rewrite\" "),Utf8);
        string zip=Path.Combine(work,"icons.zip"), apk=Path.Combine(work,"resources.apk");
        Run(aapt,null,"compile","--dir",res,"-o",zip);
        Run(aapt,null,"link","-I",androidJar,"--manifest",xml,"-o",apk,zip);
        return apk;
    }

    private static void CopyTemplate(string path, ZipArchive output, bool omitResources=false)
    {
        using (ZipArchive input = ZipFile.OpenRead(path))
        {
            foreach (ZipArchiveEntry item in input.Entries)
            {
                if (omitResources && (item.FullName=="resources.arsc" || item.FullName=="AndroidManifest.xml")) continue;
                if (item.Name.Length == 0)
                    continue;
                var level = item.FullName.StartsWith("lib/", StringComparison.Ordinal) || item.FullName == "resources.arsc"
                    ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                using (Stream from = item.Open())
                using (Stream to = output.CreateEntry(item.FullName, level).Open())
                    from.CopyTo(to, 1024 * 1024);
            }
        }
    }

    private static void AddAsset(Stream entry, Asset asset, HashAlgorithm hash, byte[] buffer)
    {
        byte[] metadata = Utf8.GetBytes(asset.RelativePath + "\0" +
            asset.File.Length.ToString(CultureInfo.InvariantCulture) + "\0");
        hash.TransformBlock(metadata, 0, metadata.Length, metadata, 0);
        using (Stream input = File.OpenRead(asset.File.FullName))
        {
            long copied = 0;
            int count;
            while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
            {
                entry.Write(buffer, 0, count);
                hash.TransformBlock(buffer, 0, count, buffer, 0);
                copied += count;
            }
            if (copied != asset.File.Length)
                throw new IOException("The game changed during conversion: " + asset.RelativePath);
        }
    }

    private static void WriteProperties(ZipArchive output, string name, string contents)
    {
        using (var writer = new StreamWriter(output.CreateEntry(name, CompressionLevel.Optimal).Open(), Utf8))
            writer.Write(contents);
    }

    private static string EnsureSigningKey(string directory, string keytool)
    {
        RejectLinks(directory);
        Directory.CreateDirectory(directory);
        using (File.Open(Path.Combine(directory, "signing.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            string key = Path.Combine(directory, "rewriteplus.p12");
            string secret = Path.Combine(directory, "password.txt");
            RejectLinks(key);
            RejectLinks(secret);
            if (!File.Exists(key))
            {
                string newPassword = Guid.NewGuid().ToString("N");
                try
                {
                    Run(keytool, newPassword, "-genkeypair", "-keystore", key, "-storetype", "PKCS12",
                        "-storepass:env", "REWRITE_APK_PASSWORD", "-alias", "rewriteplus", "-keyalg", "RSA",
                        "-keysize", "3072", "-validity", "10000", "-dname", "CN=Rewrite Plus Local Build");
                    File.WriteAllText(secret, newPassword, Utf8);
                }
                catch
                {
                    File.Delete(key);
                    throw;
                }
            }
            return File.ReadAllText(Require(secret), Utf8).Trim();
        }
    }

    private static void FinishApk(string raw, string output, string java, string jar, string signer, string align,
        string keystore, string password)
    {
        StoreAndroidResourceTable(raw, jar);
        string aligned = Path.Combine(Path.GetDirectoryName(raw), "aligned.apk");
        Run(align, null, "-P", "16", "-f", "4", raw, aligned);
        File.Delete(raw);
        for (int attempt = 0; ; attempt++)
        {
            Run(java, password, "-jar", signer, "sign", "--ks", keystore, "--ks-key-alias", "rewriteplus",
                "--ks-pass", "env:REWRITE_APK_PASSWORD", "--v1-signing-enabled", "false",
                "--v2-signing-enabled", "true", "--v4-signing-enabled", "false", "--out", output, aligned);
            try
            {
                VerifySignature(java, signer, output);
                break;
            }
            catch (IOException)
            {
                if (attempt != 0)
                    throw;
                Report("Retrying signing for {0}.", Path.GetFileName(output));
                File.Delete(output);
            }
        }
        File.Delete(aligned);
        Run(align, null, "-c", "-P", "16", "4", output);
    }

    private static void StoreAndroidResourceTable(string apk, string jar)
    {
        // .NET Framework's NoCompression can still write a DEFLATE entry. Android requires STORE.
        string directory = Path.GetDirectoryName(apk);
        string table = Path.Combine(directory, "resources.arsc");
        using (ZipArchive input = ZipFile.OpenRead(apk))
        {
            ZipArchiveEntry entry = input.GetEntry("resources.arsc");
            if (entry == null)
                return;
            entry.ExtractToFile(table);
        }
        try
        {
            Run(jar, null, "-J-Djava.io.tmpdir=" + directory, "--update", "--file", apk,
                "--no-compress", "--no-manifest", "-C", directory, "resources.arsc");
        }
        finally
        {
            File.Delete(table);
        }
    }

    private static void VerifySignature(string java, string signer, string apk)
    {
        Run(java, null, "-jar", signer, "verify", "--min-sdk-version", "28", "--max-sdk-version", "35", apk);
        Run(java, null, "-jar", signer, "verify", "--min-sdk-version", "35", "--max-sdk-version", "35", apk);
    }

    private static void Install(string directory, string serial)
    {
        directory = Path.GetFullPath(directory);
        var apks = Directory.GetFiles(directory, "split_payload*.apk").OrderBy(name => name, StringComparer.Ordinal).ToList();
        if (apks.Count == 0)
            throw new IOException("No asset APKs in " + directory);
        apks.Insert(0, Require(Path.Combine(directory, "RewritePlus.apk")));
        string tools = Path.Combine(Root, "tools");
        string sdk = Directory.GetDirectories(tools)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "lib", "apksigner.jar")));
        string jdk = Directory.GetDirectories(tools)
            .FirstOrDefault(dir => File.Exists(Path.Combine(dir, "bin", "keytool.exe")));
        if (sdk == null || jdk == null)
            throw new IOException("Keep the Android Build Tools and Java toolchain beside the converter.");
        Report("Verifying {0} APK signatures before installation.", apks.Count);
        foreach (string apk in apks)
            VerifySignature(Path.Combine(jdk, "bin", "java.exe"), Path.Combine(sdk, "lib", "apksigner.jar"), apk);

        string localAdb = Path.Combine(tools, "platform-tools", "adb.exe");
        var arguments = new List<string>();
        if (!string.IsNullOrEmpty(serial))
            arguments.AddRange(new[] { "-s", serial });
        arguments.AddRange(new[] { "install-multiple", "-r" });
        arguments.AddRange(apks);
        Report("Transferring and installing all APKs. Keep the phone connected...");
        Run(File.Exists(localAdb) ? localAdb : "adb.exe", null, arguments.ToArray());
    }

    private static bool IsInside(string path, string parent)
    {
        path = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        parent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar);
        return path.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static void RejectLinks(string path)
    {
        for (string current = Path.GetFullPath(path); !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current))
        {
            if ((Directory.Exists(current) || File.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Use a regular path instead of a link: " + current);
        }
    }

    private static string Require(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Required file is missing: " + path, path);
        return path;
    }

    private static string Quote(string argument)
    {
        return "\"" + Regex.Replace(argument, "(\\\\*)\"|(\\\\+)$", match =>
            match.Groups[1].Success ? match.Groups[1].Value + match.Groups[1].Value + "\\\"" :
                match.Groups[2].Value + match.Groups[2].Value) + "\"";
    }

    private static void Run(string executable, string password, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable, string.Join(" ", arguments.Select(Quote)))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Root
        };
        if (password != null)
            info.EnvironmentVariables["REWRITE_APK_PASSWORD"] = password;
        using (Process process = Process.Start(info))
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            string errors = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new IOException(Path.GetFileName(executable) + " exited with code " + process.ExitCode + Environment.NewLine + errors + stdout.Result);
        }
    }
}
