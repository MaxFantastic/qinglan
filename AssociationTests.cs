using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace Qinglan;

public static class AssociationTests
{
    public static int Run(string output)
    {
        output = Path.GetFullPath(output); Directory.CreateDirectory(output);
        Environment.SetEnvironmentVariable("QINGLAN_DATA_DIR", Path.Combine(output, "data"));
        string testKey = @"Software\QinglanPrototype\AssociationTests\" + Guid.NewGuid().ToString("N");
        var results = new List<object>(); bool allPassed = true;
        void Check(string test, bool passed) { results.Add(new { test, passed }); allPassed &= passed; }
        static bool Rejects(Action action) { try { action(); return false; } catch { return true; } }
        try
        {
            string executable = Path.Combine(output, "程序 位置", "Qinglan.exe"); Directory.CreateDirectory(Path.GetDirectoryName(executable)!); File.WriteAllBytes(executable, [0, 1, 2, 3]);
            string next = Path.Combine(output, "新版 程序", "Qinglan.exe"); Directory.CreateDirectory(Path.GetDirectoryName(next)!); File.Copy(executable, next);
            Check("format-catalog-matches-viewer-supported-extensions", FileAssociations.Formats.Select(f => f.Extension).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(PhotoItem.Extensions));
            Check("common-selection-excludes-experimental-raw", FileAssociations.Formats.Where(f => f.Common).All(f => !f.Group.Contains("RAW")));
            Check("normalize-case-and-duplicates", FileAssociations.Normalize([" .PNG ", ".jpg", ".png"]).SequenceEqual(new[] { ".jpg", ".png" }));
            Check("reject-unknown-and-registry-path-injection", Rejects(() => FileAssociations.Normalize([".exe"])) && Rejects(() => FileAssociations.Normalize([@".jpg\shell"])));
            Check("reject-empty-selection", Rejects(() => FileAssociations.Normalize([])));
            string command = FileAssociations.OpenCommand(executable), file = Path.Combine(output, "中文 相册", "照片 & 100% #1.png");
            var tokens = SplitCommand(command.Replace("%1", file));
            Check("quoted-open-command-preserves-executable-and-one-unicode-file", tokens.SequenceEqual(new[] { executable, "--open", file }));
            Check("reject-relative-or-quoted-executable-paths", Rejects(() => FileAssociations.OpenCommand("Qinglan.exe")) && Rejects(() => FileAssociations.OpenCommand("C:\\bad\"path.exe")));
            Check("default-settings-link-uses-per-user-registered-name", FileAssociations.SettingsUri == "ms-settings:defaultapps?registeredAppUser=Qinglan");
            Check("startup-no-arguments", StartupArguments.InitialPath([]) == null);
            Check("startup-associated-file-retains-spaces-and-unicode", StartupArguments.InitialPath(["--open", file]) == Path.GetFullPath(file));
            Check("startup-legacy-file-and-directory-arguments", StartupArguments.InitialPath([file]) == file && StartupArguments.InitialPath([output]) == output);
            Check("startup-filename-looking-like-worker-switch-stays-a-path", StartupArguments.InitialPath(["--open", Path.Combine(output, "--worker.png")]) == Path.Combine(output, "--worker.png"));
            Check("startup-missing-path-is-rejected", Rejects(() => StartupArguments.InitialPath(["--open"])) && Rejects(() => StartupArguments.InitialPath(["--open", ""])));
            using (var root = Registry.CurrentUser.CreateSubKey(testKey, true))
            {
                const string jpg = @"Software\Classes\.jpg";
                const string choice = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.jpg\UserChoice";
                using (var key = root.CreateSubKey(jpg)) key.SetValue("", "OtherApp.Jpeg");
                using (var key = root.CreateSubKey(jpg + @"\OpenWithProgids")) key.SetValue("OtherApp.Jpeg", Array.Empty<byte>(), RegistryValueKind.None);
                using (var key = root.CreateSubKey(choice)) { key.SetValue("ProgId", "OtherApp.Jpeg"); key.SetValue("Hash", "untouched-sentinel"); }
                using (var key = root.CreateSubKey(@"Software\RegisteredApplications")) key.SetValue("OtherApp", @"Software\OtherApp\Capabilities");
                int notify = 0, mutations = 0;
                FileAssociations.Register(root, executable, [".jpg", ".png", ".gif"], () => notify++, i => mutations = i);
                Check("selected-formats-registered-only", FileAssociations.ReadRegistered(root).SequenceEqual(new[] { ".jpg", ".png", ".gif" }));
                Check("registered-app-capabilities-point-to-owned-key", Value(root, @"Software\RegisteredApplications", FileAssociations.RegisteredName) as string == FileAssociations.CapabilitiesPath);
                Check("progid-open-command-is-quoted", Value(root, @"Software\Classes\" + FileAssociations.ProgId + @"\shell\open\command", "") as string == command);
                Check("open-with-executable-command-matches-progid", Value(root, FileAssociations.ApplicationsPath + @"\shell\open\command", "") as string == command);
                using (var key = root.OpenSubKey(jpg + @"\OpenWithProgids")) Check("open-with-progid-uses-reg-none", key!.GetValueKind(FileAssociations.ProgId) == RegistryValueKind.None);
                Check("image-icon-follows-current-executable", Value(root, @"Software\Classes\" + FileAssociations.ProgId + @"\DefaultIcon", "") as string == '"' + executable + "\",0");
                Check("extension-default-and-userchoice-remain-untouched", (string?)Value(root, jpg, "") == "OtherApp.Jpeg" && (string?)Value(root, choice, "ProgId") == "OtherApp.Jpeg" && (string?)Value(root, choice, "Hash") == "untouched-sentinel");
                Check("other-app-openwith-and-registration-preserved", Value(root, jpg + @"\OpenWithProgids", "OtherApp.Jpeg") is byte[] && (string?)Value(root, @"Software\RegisteredApplications", "OtherApp") == @"Software\OtherApp\Capabilities");
                Check("shell-notified-once-after-success", notify == 1);
                string beforeRepeat = Snapshot(root); FileAssociations.Register(root, executable, [".jpg", ".png", ".gif"], () => { });
                Check("registration-is-idempotent", beforeRepeat == Snapshot(root));
                string beforeInvalid = Snapshot(root);
                Check("invalid-input-does-not-partially-write", Rejects(() => FileAssociations.Register(root, executable, [".bad"], () => { })) && Snapshot(root) == beforeInvalid);
                Check("missing-executable-does-not-partially-write", Rejects(() => FileAssociations.Register(root, Path.Combine(output, "missing.exe"), [".jpg"], () => { })) && Snapshot(root) == beforeInvalid);
                foreach (int failAfter in new[] { 1, 38, mutations })
                {
                    int failedNotify = 0; string beforeFailure = Snapshot(root);
                    bool failed = Rejects(() => FileAssociations.Register(root, next, [".webp", ".heic"], () => failedNotify++, i => { if (i == failAfter) throw new IOException("injected failure"); }));
                    Check($"rollback-restores-typed-values-and-removes-new-keys-after-{failAfter}", failed && failedNotify == 0 && Snapshot(root) == beforeFailure);
                }
                using (var key = root.OpenSubKey(choice, true)) key!.SetValue("ProgId", FileAssociations.ProgId);
                FileAssociations.Register(root, next, [".png", ".webp"], () => { });
                Check("updating-selection-removes-old-candidate-entries", FileAssociations.ReadRegistered(root).SequenceEqual(new[] { ".png", ".webp" }) && Value(root, jpg + @"\OpenWithProgids", FileAssociations.ProgId) == null && Value(root, FileAssociations.ApplicationsPath + @"\SupportedTypes", ".gif") == null);
                Check("re-registering-updates-executable-path", FileAssociations.ReadExecutable(root) == next && (string?)Value(root, FileAssociations.ApplicationsPath + @"\shell\open\command", "") == FileAssociations.OpenCommand(next));
                Check("removed-candidates-keep-existing-default-handlers-valid", (string?)Value(root, choice, "ProgId") == FileAssociations.ProgId && (string?)Value(root, choice, "Hash") == "untouched-sentinel" && Value(root, @"Software\Classes\" + FileAssociations.ProgId + @"\shell\open\command", "") != null);
                Check("original-other-app-values-still-present-after-update", (string?)Value(root, jpg, "") == "OtherApp.Jpeg" && Value(root, jpg + @"\OpenWithProgids", "OtherApp.Jpeg") is byte[]);
            }
            using (var empty = Registry.CurrentUser.CreateSubKey(testKey + @"\Fresh"))
            {
                bool failed = Rejects(() => FileAssociations.Register(empty, executable, [".png"], () => { }, i => { if (i == 18) throw new IOException("injected new-registration failure"); }));
                Check("failed-first-registration-cleans-up-created-keys", failed && empty.SubKeyCount == 0 && empty.ValueCount == 0);
            }
            var owner = new MainWindow(null);
            try
            {
                var dialog = new AssociationDialog(owner);
                try
                {
                    Check("association-dialog-constructs-with-current-theme-resources", dialog.SelectedCount > 0 && dialog.SelectedCount <= FileAssociations.Formats.Count);
                    foreach (int width in new[] { 650, 740 })
                    {
                        dialog.LayoutRoot.Measure(new Size(width, 530)); dialog.LayoutRoot.Arrange(new Rect(0, 0, width, 530)); dialog.LayoutRoot.UpdateLayout();
                        Check($"association-dialog-actions-fit-and-formats-scroll-{width}", dialog.FooterButtons.ActualWidth <= width - 52 && dialog.FormatScroller.ActualHeight >= 90 && dialog.FooterButtons.ActualHeight <= 55);
                    }
                }
                finally { dialog.Close(); }
            }
            finally { owner.Close(); }
        }
        catch (Exception ex) { results.Add(new { test = "association-regression", passed = false, error = ex.ToString() }); allPassed = false; }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(testKey, false); }
            catch (Exception ex) { results.Add(new { test = "cleanup-private-registry-fixture", passed = false, error = ex.Message }); allPassed = false; }
        }
        File.WriteAllText(Path.Combine(output, "association-test-report.json"), JsonSerializer.Serialize(new { version = "0.6.0", allPassed, scope = "注册写入和故障回滚仅使用当前用户下 GUID 隔离的测试注册表子树，完成后移除。未改变真实图片格式的候选应用或用户默认选择；界面只在内存构造和测量。", tests = results }, new JsonSerializerOptions { WriteIndented = true }));
        return allPassed ? 0 : 1;
    }
    private static object? Value(RegistryKey root, string path, string name) { using var key = root.OpenSubKey(path); return key?.GetValue(name); }
    private static string Snapshot(RegistryKey root)
    {
        var rows = new List<object>();
        void Visit(RegistryKey key, string path)
        {
            rows.Add(new { path });
            foreach (string name in key.GetValueNames().Order(StringComparer.OrdinalIgnoreCase)) rows.Add(new { path, name, kind = key.GetValueKind(name), value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) });
            foreach (string name in key.GetSubKeyNames().Order(StringComparer.OrdinalIgnoreCase)) { using var child = key.OpenSubKey(name)!; Visit(child, path + "\\" + name); }
        }
        Visit(root, ""); return JsonSerializer.Serialize(rows);
    }
    private static string[] SplitCommand(string command)
    {
        IntPtr result = CommandLineToArgvW(command, out int count); if (result == IntPtr.Zero) throw new IOException("无法解析测试命令行");
        try { return Enumerable.Range(0, count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(result, i * IntPtr.Size))!).ToArray(); }
        finally { LocalFree(result); }
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}
