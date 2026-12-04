using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class InstallerProgram
{
    private const string ProductName = "Portal NFS-e";
    private const string RegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PortalNfseLocal";
    private static readonly string InstallRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", ProductName);

    private static bool IsInstalledPanelRunning()
    {
        string installedExe = Path.GetFullPath(Path.Combine(InstallRoot, "NfsePainel.exe"));
        foreach (Process process in Process.GetProcessesByName("NfsePainel"))
        {
            try
            {
                if (String.Equals(Path.GetFullPath(process.MainModule.FileName), installedExe, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
            finally { process.Dispose(); }
        }
        return false;
    }

    [STAThread]
    private static void Main(string[] args)
    {
#if UNINSTALLER
        if (args.Length > 0 && args[0] == "--remove")
        {
            RemoveAfterParent(args);
            return;
        }
        RunUninstaller();
#else
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (args.Length > 0 && args[0] == "--install-silent")
        {
            try { Install(true, false); }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "Não foi possível instalar", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.ExitCode = 1;
            }
            return;
        }
        Application.Run(new InstallerWindow());
#endif
    }

#if !UNINSTALLER
    private static void Install(bool createDesktopShortcut, bool showSuccess)
    {
        if (IsInstalledPanelRunning())
            throw new InvalidOperationException("Feche o painel NFS-e antes de instalar ou atualizar.");

        string stage = Path.Combine(Path.GetTempPath(), "PortalNfse-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(stage);
            ExtractPayload(stage);
            CopyDirectory(stage, InstallRoot);
            WriteResource("PortalNfseUninstaller.exe", Path.Combine(InstallRoot, "Uninstall.exe"));
            CreateShortcuts(createDesktopShortcut);
            RegisterInstall();
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }

        if (showSuccess)
        {
            MessageBox.Show("O painel foi instalado. Os atalhos estão na Área de Trabalho e no Menu Iniciar.",
                "Portal NFS-e instalado", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Process.Start(new ProcessStartInfo(Path.Combine(InstallRoot, "NfsePainel.exe"))
            {
                WorkingDirectory = InstallRoot,
                UseShellExecute = true
            });
        }
    }

    private static void ExtractPayload(string destination)
    {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("PortalNfsePayload.zip"))
        {
            if (stream == null) throw new InvalidOperationException("O pacote do painel está incompleto.");
            using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                string root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(destination, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("O pacote contém um caminho inválido.");
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(target);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (Stream input = entry.Open())
                    using (FileStream output = File.Create(target)) input.CopyTo(output);
                }
            }
        }
    }

    private static void WriteResource(string name, string path)
    {
        using (Stream input = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        {
            if (input == null) throw new InvalidOperationException("Não foi possível preparar a desinstalação.");
            using (FileStream output = File.Create(path)) input.CopyTo(output);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
        foreach (string directory in Directory.GetDirectories(source))
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
    }

    private static void CreateShortcuts(bool createDesktopShortcut)
    {
        string exe = Path.Combine(InstallRoot, "NfsePainel.exe");
        string menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", ProductName);
        Directory.CreateDirectory(menu);
        CreateShortcut(Path.Combine(menu, "Abrir Portal NFS-e.lnk"), exe,
            "Consultar e baixar NFS-e emitidas do Portal Nacional");
        CreateShortcut(Path.Combine(menu, "Desinstalar Portal NFS-e.lnk"), Path.Combine(InstallRoot, "Uninstall.exe"),
            "Remover o painel local de NFS-e", "--uninstall");
        if (createDesktopShortcut)
            CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Portal NFS-e.lnk"),
                exe, "Consultar e baixar NFS-e emitidas do Portal Nacional");
    }

    private static void CreateShortcut(string linkPath, string target, string description, string arguments = "")
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) throw new InvalidOperationException("O Windows não disponibilizou a criação de atalhos.");
        object shell = Activator.CreateInstance(shellType);
        object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { linkPath });
        Type type = shortcut.GetType();
        type.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { target });
        type.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { InstallRoot });
        type.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, new object[] { target + ",0" });
        type.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { description });
        type.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { arguments });
        type.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        Marshal.FinalReleaseComObject(shortcut);
        Marshal.FinalReleaseComObject(shell);
    }

    private static void RegisterInstall()
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryKey))
        {
            key.SetValue("DisplayName", "Painel local de NFS-e");
            key.SetValue("DisplayVersion", "1.0.0");
            key.SetValue("Publisher", "Portal NFS-e Local");
            key.SetValue("InstallLocation", InstallRoot);
            key.SetValue("UninstallString", "\"" + Path.Combine(InstallRoot, "Uninstall.exe") + "\" --uninstall");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
    }

    private sealed class InstallerWindow : Form
    {
        private readonly CheckBox desktopShortcut;
        private readonly ProgressBar progress;
        private readonly Button installButton;

        public InstallerWindow()
        {
            Text = "Instalar Portal NFS-e";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(480, 245);
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

            Label title = new Label { Text = "Painel local de NFS-e", Font = new Font("Segoe UI", 15, FontStyle.Bold), AutoSize = true, Left = 24, Top = 20 };
            Label path = new Label { Text = "Instalação: " + InstallRoot, AutoSize = false, Left = 26, Top = 62, Width = 430, Height = 42 };
            Label note = new Label { Text = "O runtime está incluído. O A1 e a senha não fazem parte do instalador.", AutoSize = false, Left = 26, Top = 110, Width = 430, Height = 36 };
            desktopShortcut = new CheckBox { Text = "Criar atalho na Área de Trabalho", Checked = true, AutoSize = true, Left = 26, Top = 153 };
            progress = new ProgressBar { Left = 26, Top = 184, Width = 428, Height = 12, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 25, Visible = false };
            installButton = new Button { Text = "Instalar", Left = 342, Top = 208, Width = 112, Height = 28, DialogResult = DialogResult.None };
            installButton.Click += InstallClicked;
            Controls.Add(title); Controls.Add(path); Controls.Add(note); Controls.Add(desktopShortcut); Controls.Add(progress); Controls.Add(installButton);
            AcceptButton = installButton;
        }

        private void InstallClicked(object sender, EventArgs args)
        {
            installButton.Enabled = false;
            desktopShortcut.Enabled = false;
            progress.Visible = true;
            try
            {
                Install(desktopShortcut.Checked, true);
                Close();
            }
            catch (Exception exception)
            {
                progress.Visible = false;
                installButton.Enabled = true;
                desktopShortcut.Enabled = true;
                MessageBox.Show(exception.Message, "Não foi possível instalar", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
#endif

#if UNINSTALLER
    private static void RunUninstaller()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        DialogResult answer = MessageBox.Show(
            "Remover o painel e seus atalhos? Os XMLs e logs em Documentos\\NFS-e serão mantidos.",
            "Desinstalar Portal NFS-e", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;
        if (IsInstalledPanelRunning())
        {
            MessageBox.Show("Feche o painel antes de desinstalar.", "Portal NFS-e", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string menu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", ProductName);
        string desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Portal NFS-e.lnk");
        try { File.Delete(desktop); } catch { }
        try { if (Directory.Exists(menu)) Directory.Delete(menu, true); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(RegistryKey, false); } catch { }

        string helper = Path.Combine(Path.GetTempPath(), "PortalNfseRemove-" + Guid.NewGuid().ToString("N") + ".exe");
        File.Copy(Application.ExecutablePath, helper);
        Process.Start(new ProcessStartInfo(helper, "--remove \"" + InstallRoot + "\" " + Process.GetCurrentProcess().Id)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        });
        Application.Exit();
    }

    private static void RemoveAfterParent(string[] args)
    {
        if (args.Length != 3 || !String.Equals(Path.GetFullPath(args[1]), Path.GetFullPath(InstallRoot), StringComparison.OrdinalIgnoreCase))
            return;
        int parentId;
        if (!Int32.TryParse(args[2], out parentId)) return;
        try
        {
            using (Process parent = Process.GetProcessById(parentId)) parent.WaitForExit(30000);
        }
        catch { }
        try { if (Directory.Exists(InstallRoot)) Directory.Delete(InstallRoot, true); }
        catch { }
        MoveFileEx(Application.ExecutablePath, null, 4);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);
#endif
}

