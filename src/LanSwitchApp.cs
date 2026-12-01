using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("LAN Switch")]
[assembly: AssemblyDescription("Switch an Ethernet adapter between LAN-to-LAN static and DHCP")]
[assembly: AssemblyProduct("LAN Switch")]
[assembly: AssemblyCompany("LAN Switch contributors")]
[assembly: AssemblyCopyright("Copyright (c) 2026 LAN Switch contributors")]
[assembly: AssemblyInformationalVersion("1.0.0")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace LanSwitchApp
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length >= 2 && string.Equals(args[0], "--set", StringComparison.OrdinalIgnoreCase))
            {
                string adapter = null;
                for (int i = 2; i + 1 < args.Length; i++)
                {
                    if (string.Equals(args[i], "--adapter", StringComparison.OrdinalIgnoreCase))
                    {
                        adapter = args[i + 1];
                        break;
                    }
                }
                int code = string.Equals(args[1], "auto", StringComparison.OrdinalIgnoreCase)
                    ? NetOps.Auto(adapter)
                    : NetOps.Switch(adapter, args[1]);
                Environment.Exit(code);
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }

    public class AppSettings
    {
        public string LanIp = "192.168.10.2";
        public int LanPrefix = 24;

        public static string FilePath
        {
            get { return Path.Combine(Application.StartupPath, "settings.ini"); }
        }

        public string Mask
        {
            get
            {
                uint mask = 0xFFFFFFFFu << (32 - LanPrefix);
                return string.Format("{0}.{1}.{2}.{3}",
                    (mask >> 24) & 0xFF, (mask >> 16) & 0xFF, (mask >> 8) & 0xFF, mask & 0xFF);
            }
        }

        public static AppSettings Load()
        {
            AppSettings s = new AppSettings();
            try
            {
                if (File.Exists(FilePath))
                {
                    foreach (string raw in File.ReadAllLines(FilePath))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                        string val = line.Substring(eq + 1).Trim();
                        if (key == "lanip")
                        {
                            IPAddress parsed;
                            if (IPAddress.TryParse(val, out parsed)) s.LanIp = val;
                        }
                        else if (key == "lanprefix")
                        {
                            int p;
                            if (int.TryParse(val, out p) && p >= 1 && p <= 32) s.LanPrefix = p;
                        }
                    }
                }
            }
            catch { }
            return s;
        }

        public bool Save()
        {
            try
            {
                File.WriteAllText(FilePath,
                    "" +
                    "" +
                    "LanIp=" + LanIp + "\r\n" +
                    "LanPrefix=" + LanPrefix + "\r\n");
                return true;
            }
            catch { return false; }
        }
    }

    public class AdapterInfo
    {
        public string Name = "";
        public string Description = "";
        public string Guid = "";
        public bool LinkUp;
        public bool Dhcp;
        public string Ip = "";
        public string Gateway = "";
        public string Dns = "";
        public string Mac = "";
        public long Speed;

        public string Display
        {
            get { return Name + "  -  " + Description; }
        }

        public override string ToString()
        {
            return Display;
        }
    }

    static class NetOps
    {
        private const string HelperScript = @"
$ErrorActionPreference = 'Stop'
$alias = '__ALIAS__'
$mode = '__MODE__'
$ip = '__IP__'
$prefix = __PREFIX__
$mask = '__MASK__'
$log = Join-Path $env:LOCALAPPDATA 'LanSwitchApp.log'
function Write-HelperLog([string]$m) {
    try { Add-Content -LiteralPath $log -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + '  helper: ' + $m) } catch {}
}
function Get-IfaceKey {
    $adapter = Get-NetAdapter -Name $alias -ErrorAction Stop
    return 'HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\' + $adapter.InterfaceGuid
}
function Get-PersistentDhcp {
    $key = Get-IfaceKey
    $value = (Get-ItemProperty -Path $key -Name EnableDHCP -ErrorAction SilentlyContinue).EnableDHCP
    if ($null -eq $value) { return -1 }
    return [int]$value
}
function Set-PersistentMode([bool]$dhcp) {
    $key = Get-IfaceKey
    if ($dhcp) {
        Set-ItemProperty -Path $key -Name EnableDHCP -Value 1 -Type DWord
        Remove-ItemProperty -Path $key -Name IPAddress -ErrorAction SilentlyContinue
        Remove-ItemProperty -Path $key -Name SubnetMask -ErrorAction SilentlyContinue
        Remove-ItemProperty -Path $key -Name DefaultGateway -ErrorAction SilentlyContinue
        Remove-ItemProperty -Path $key -Name NameServer -ErrorAction SilentlyContinue
    } else {
        Set-ItemProperty -Path $key -Name EnableDHCP -Value 0 -Type DWord
        Set-ItemProperty -Path $key -Name IPAddress -Value @($ip) -Type MultiString
        Set-ItemProperty -Path $key -Name SubnetMask -Value @($mask) -Type MultiString
        Remove-ItemProperty -Path $key -Name DefaultGateway -ErrorAction SilentlyContinue
        Remove-ItemProperty -Path $key -Name NameServer -ErrorAction SilentlyContinue
    }
}
function Restart-Iface {
    try {
        Restart-NetAdapter -Name $alias -Confirm:$false -ErrorAction Stop
    } catch {
        Write-HelperLog ('restart note: ' + $_.Exception.Message)
    }
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Seconds 1
        $adapter = Get-NetAdapter -Name $alias -ErrorAction SilentlyContinue
        if ($adapter) { break }
    }
    Start-Sleep -Seconds 2
}
function Get-DhcpState {
    $iface = Get-NetIPInterface -InterfaceAlias $alias -AddressFamily IPv4 -ErrorAction SilentlyContinue
    if ($iface) { return [string]$iface.Dhcp }
    return 'Unknown'
}
function Remove-OtherIPv4([string]$keep) {
    Get-NetIPAddress -InterfaceAlias $alias -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { $_.IPAddress -ne $keep } |
        Remove-NetIPAddress -Confirm:$false -ErrorAction SilentlyContinue
}
function Ensure-StaticAddress {
    $found = Get-NetIPAddress -InterfaceAlias $alias -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { $_.IPAddress -eq $ip }
    if (-not $found) {
        New-NetIPAddress -InterfaceAlias $alias -IPAddress $ip -PrefixLength $prefix -ErrorAction Stop | Out-Null
    }
}
try {
    if ($mode -eq 'lan') {
        try { Set-NetIPInterface -InterfaceAlias $alias -AddressFamily IPv4 -Dhcp Disabled -ErrorAction Stop } catch { }
        if (((Get-DhcpState) -ne 'Disabled') -or ((Get-PersistentDhcp) -ne 0)) {
            Write-HelperLog 'DHCP did not disable cleanly, using persistent fallback'
            Set-PersistentMode $false
            Restart-Iface
        }
        Remove-OtherIPv4 $ip
        try {
            Ensure-StaticAddress
        } catch {
            Write-HelperLog ('static add failed: ' + $_.Exception.Message + ', retrying with restart')
            Set-PersistentMode $false
            Restart-Iface
            Remove-OtherIPv4 $ip
            Ensure-StaticAddress
        }
        Remove-NetRoute -InterfaceAlias $alias -DestinationPrefix '0.0.0.0/0' -Confirm:$false -ErrorAction SilentlyContinue
        Set-DnsClientServerAddress -InterfaceAlias $alias -ResetServerAddresses -ErrorAction SilentlyContinue
        if ((Get-DhcpState) -ne 'Disabled') { throw 'DHCP is still enabled after LAN switch' }
        if (-not (Get-NetIPAddress -InterfaceAlias $alias -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -eq $ip })) { throw 'Static address was not applied' }
        Write-HelperLog ('LAN applied: ' + $ip + '/' + $prefix + ' (' + $mask + ')')
    } else {
        try { Set-NetIPInterface -InterfaceAlias $alias -AddressFamily IPv4 -Dhcp Enabled -ErrorAction Stop } catch { }
        if (((Get-DhcpState) -ne 'Enabled') -or ((Get-PersistentDhcp) -ne 1)) {
            Write-HelperLog 'DHCP did not enable cleanly, using persistent fallback'
            Set-PersistentMode $true
            Restart-Iface
        }
        Get-NetIPAddress -InterfaceAlias $alias -AddressFamily IPv4 -ErrorAction SilentlyContinue |
            Where-Object { $_.PrefixOrigin -ne 'Dhcp' } |
            Remove-NetIPAddress -Confirm:$false -ErrorAction SilentlyContinue
        Set-DnsClientServerAddress -InterfaceAlias $alias -ResetServerAddresses -ErrorAction SilentlyContinue
        $renewArgs = '/renew ""' + $alias + '""'
        $renew = Start-Process -FilePath 'ipconfig.exe' -ArgumentList $renewArgs -WindowStyle Hidden -PassThru
        if (-not $renew.WaitForExit(15000)) { try { $renew.Kill() } catch {} }
        $flush = Start-Process -FilePath 'ipconfig.exe' -ArgumentList '/flushdns' -WindowStyle Hidden -PassThru
        if (-not $flush.WaitForExit(5000)) { try { $flush.Kill() } catch {} }
        if ((Get-DhcpState) -ne 'Enabled') { throw 'DHCP is still disabled after Internet switch' }
        Write-HelperLog 'DHCP applied'
    }
    exit 0
} catch {
    Write-HelperLog ('ERROR ' + $_.Exception.Message)
    exit 1
}
";

        public static string LogPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LanSwitchApp.log"); }
        }

        public static void Log(string message)
        {
            try { File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + "\r\n"); } catch { }
        }

        public static List<AdapterInfo> GetAdapters()
        {
            List<AdapterInfo> result = new List<AdapterInfo>();
            Dictionary<string, bool> link = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, long> speeds = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<string>> ipv4 = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<string>> gateways = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<string>> dnsServers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    link[ni.Name] = ni.OperationalStatus == OperationalStatus.Up;
                    try { speeds[ni.Name] = ni.Speed; } catch { }

                    try
                    {
                        IPInterfaceProperties props = ni.GetIPProperties();

                        List<string> addresses = new List<string>();
                        foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                        {
                            if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                                addresses.Add(ua.Address.ToString());
                        }
                        ipv4[ni.Name] = addresses;

                        List<string> routes = new List<string>();
                        foreach (GatewayIPAddressInformation gw in props.GatewayAddresses)
                        {
                            if (gw.Address.AddressFamily == AddressFamily.InterNetwork)
                                routes.Add(gw.Address.ToString());
                        }
                        gateways[ni.Name] = routes;

                        List<string> servers = new List<string>();
                        foreach (IPAddress server in props.DnsAddresses)
                        {
                            if (server.AddressFamily == AddressFamily.InterNetwork)
                                servers.Add(server.ToString());
                        }
                        dnsServers[ni.Name] = servers;
                    }
                    catch { }
                }
            }
            catch { }

            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT NetConnectionID, Description, GUID, PNPDeviceID FROM Win32_NetworkAdapter WHERE NetConnectionID IS NOT NULL"))
                {
                    foreach (ManagementObject mo in searcher.Get())
                    {
                        string name = Convert.ToString(mo["NetConnectionID"]);
                        string desc = Convert.ToString(mo["Description"]);
                        string guid = Convert.ToString(mo["GUID"]);
                        string pnp = Convert.ToString(mo["PNPDeviceID"]);

                        if (name.Length == 0 || guid.Length == 0) continue;
                        if (pnp.Length == 0 || pnp.StartsWith("ROOT\\", StringComparison.OrdinalIgnoreCase)) continue;
                        if (IsWirelessOrVirtual(name, desc)) continue;
                        if (!seen.Add(name)) continue;

                        AdapterInfo info = new AdapterInfo();
                        info.Name = name;
                        info.Description = desc;
                        info.Guid = guid;
                        info.LinkUp = link.ContainsKey(name) && link[name];
                        if (speeds.ContainsKey(name)) info.Speed = speeds[name];

                        try
                        {
                            using (ManagementObjectSearcher cs = new ManagementObjectSearcher(
                                "SELECT * FROM Win32_NetworkAdapterConfiguration WHERE SettingID='" + guid + "'"))
                            {
                                foreach (ManagementObject cfg in cs.Get())
                                {
                                    info.Dhcp = Convert.ToBoolean(cfg["DHCPEnabled"]);
                                    string[] ips = cfg["IPAddress"] as string[];
                                    if (ips != null)
                                    {
                                        foreach (string ip in ips)
                                        {
                                            if (ip.IndexOf(':') < 0 && !ip.StartsWith("169.254.")) { info.Ip = ip; break; }
                                        }
                                        if (info.Ip == "")
                                        {
                                            foreach (string ip in ips)
                                            {
                                                if (ip.IndexOf(':') < 0) { info.Ip = ip; break; }
                                            }
                                        }
                                    }
                                    string[] gws = cfg["DefaultIPGateway"] as string[];
                                    if (gws != null && gws.Length > 0) info.Gateway = gws[0];
                                    string[] dns = cfg["DNSServerSearchOrder"] as string[];
                                    if (dns != null && dns.Length > 0) info.Dns = string.Join(", ", dns);
                                    info.Mac = Convert.ToString(cfg["MACAddress"]);
                                    break;
                                }
                            }
                        }
                        catch { }

                        if (ipv4.ContainsKey(name))
                        {
                            bool needAddress = info.Ip == "" || info.Ip.StartsWith("169.254.");
                            if (needAddress)
                            {
                                foreach (string candidate in ipv4[name])
                                {
                                    if (!candidate.StartsWith("169.254.")) { info.Ip = candidate; break; }
                                }
                            }
                        }
                        if (info.Gateway == "" && gateways.ContainsKey(name) && gateways[name].Count > 0)
                            info.Gateway = gateways[name][0];
                        if (info.Dns == "" && dnsServers.ContainsKey(name) && dnsServers[name].Count > 0)
                            info.Dns = string.Join(", ", dnsServers[name].ToArray());

                        result.Add(info);
                    }
                }
            }
            catch { }

            result.Sort(delegate(AdapterInfo a, AdapterInfo b)
            {
                int byLink = b.LinkUp.CompareTo(a.LinkUp);
                if (byLink != 0) return byLink;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }

        private static bool IsWirelessOrVirtual(string name, string description)
        {
            string text = (name + " " + description).ToLowerInvariant();
            string[] blocked = { "wi-fi", "wifi", "wireless", "802.11", "bluetooth", "virtual", "hyper-v", "wsl", "loopback", "vpn", "tunnel", "tap-" };
            foreach (string b in blocked)
            {
                if (text.IndexOf(b, StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        private static string ResolveAdapter(string adapterName)
        {
            if (!string.IsNullOrEmpty(adapterName)) return adapterName;
            List<AdapterInfo> adapters = GetAdapters();
            return adapters.Count > 0 ? adapters[0].Name : null;
        }

        public static int Auto(string adapterName)
        {
            string alias = ResolveAdapter(adapterName);
            if (alias == null)
            {
                Log("Auto failed: no Ethernet adapter found");
                return -1;
            }

            if (HasLease(alias))
            {
                Log("Auto: existing DHCP lease on " + alias);
                return 0;
            }

            int code = Switch(alias, "dhcp");
            if (code == 0 && WaitForLease(alias, 12))
            {
                Log("Auto: DHCP lease found on " + alias);
                return 0;
            }

            Log("Auto: no DHCP lease on " + alias + ", falling back to LAN");
            return Switch(alias, "lan");
        }

        private static bool HasLease(string alias)
        {
            foreach (AdapterInfo a in GetAdapters())
            {
                if (a.Name == alias && a.Dhcp && a.Ip != "" && !a.Ip.StartsWith("169.254."))
                    return true;
            }
            return false;
        }

        private static bool WaitForLease(string alias, int seconds)
        {
            for (int i = 0; i < seconds; i++)
            {
                Thread.Sleep(1000);
                if (HasLease(alias)) return true;
            }
            return false;
        }

        public static int Switch(string adapterName, string mode)
        {
            AppSettings settings = AppSettings.Load();
            string alias = ResolveAdapter(adapterName);
            if (alias == null)
            {
                Log("Switch failed: no Ethernet adapter found");
                return -1;
            }

            try
            {
                string script = HelperScript
                    .Replace("__ALIAS__", EscapePs(alias))
                    .Replace("__MODE__", string.Equals(mode, "dhcp", StringComparison.OrdinalIgnoreCase) ? "dhcp" : "lan")
                    .Replace("__IP__", EscapePs(settings.LanIp))
                    .Replace("__PREFIX__", settings.LanPrefix.ToString())
                    .Replace("__MASK__", EscapePs(settings.Mask));

                string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                int code = Run("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + encoded);
                Log("Switch mode=" + mode + " adapter=" + alias + " exit=" + code);
                return code;
            }
            catch (Exception ex)
            {
                Log("Switch error: " + ex.Message);
                return -1;
            }
        }

        private static string EscapePs(string value)
        {
            return (value == null ? "" : value).Replace("'", "''");
        }

        public static int Run(string file, string arguments)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, arguments);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    if (!p.WaitForExit(90000))
                    {
                        try { p.Kill(); } catch { }
                        return -1;
                    }
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }
    }

    public class MainForm : Form
    {
        private AppSettings settings;
        private List<AdapterInfo> adapters = new List<AdapterInfo>();
        private string selectedName = null;
        private bool busy;
        private bool rebuilding;

        private Label lblTitle;
        private Label lblMode;
        private Label lblAdapterCaption;
        private ComboBox cmbAdapter;
        private Button btnRefresh;
        private Button btnAuto;
        private Label lblDetails;
        private Button btnInternet;
        private Button btnLan;
        private Label lblFooter;
        private Button btnSettings;
        private System.Windows.Forms.Timer timer;

        public MainForm()
        {
            settings = AppSettings.Load();

            Text = "LAN Switch";
            ClientSize = new Size(580, 440);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            Font = new Font("Segoe UI", 9F);
            AutoScaleMode = AutoScaleMode.Dpi;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            lblTitle = new Label();
            lblTitle.Text = "LAN SWITCH";
            lblTitle.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            lblTitle.ForeColor = Color.FromArgb(110, 110, 110);
            lblTitle.AutoSize = true;
            lblTitle.Location = new Point(24, 18);
            Controls.Add(lblTitle);

            btnSettings = new Button();
            btnSettings.Text = "Settings";
            btnSettings.Location = new Point(456, 14);
            btnSettings.Size = new Size(100, 28);
            btnSettings.FlatStyle = FlatStyle.Flat;
            btnSettings.FlatAppearance.BorderColor = Color.FromArgb(200, 200, 200);
            btnSettings.BackColor = Color.White;
            btnSettings.Click += delegate { OpenSettings(); };
            Controls.Add(btnSettings);

            lblMode = new Label();
            lblMode.Text = "Detecting...";
            lblMode.Font = new Font("Segoe UI Semibold", 20F, FontStyle.Bold);
            lblMode.AutoSize = false;
            lblMode.Size = new Size(536, 44);
            lblMode.Location = new Point(22, 48);
            Controls.Add(lblMode);

            lblAdapterCaption = new Label();
            lblAdapterCaption.Text = "Ethernet adapter";
            lblAdapterCaption.ForeColor = Color.FromArgb(90, 90, 90);
            lblAdapterCaption.AutoSize = true;
            lblAdapterCaption.Location = new Point(24, 104);
            Controls.Add(lblAdapterCaption);

            cmbAdapter = new ComboBox();
            cmbAdapter.Location = new Point(24, 124);
            cmbAdapter.Width = 300;
            cmbAdapter.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbAdapter.IntegralHeight = false;
            cmbAdapter.DropDownHeight = 200;
            cmbAdapter.SelectedIndexChanged += delegate
            {
                if (rebuilding) return;
                AdapterInfo a = cmbAdapter.SelectedItem as AdapterInfo;
                if (a != null)
                {
                    selectedName = a.Name;
                    UpdateStatusFrom(adapters);
                }
            };
            Controls.Add(cmbAdapter);

            btnAuto = new Button();
            btnAuto.Text = "Auto";
            btnAuto.Location = new Point(334, 123);
            btnAuto.Size = new Size(100, 28);
            btnAuto.FlatStyle = FlatStyle.Flat;
            btnAuto.FlatAppearance.BorderColor = Color.FromArgb(200, 200, 200);
            btnAuto.BackColor = Color.White;
            btnAuto.Click += delegate { AutoDetect(); };
            Controls.Add(btnAuto);

            btnRefresh = new Button();
            btnRefresh.Text = "Refresh";
            btnRefresh.Location = new Point(444, 123);
            btnRefresh.Size = new Size(112, 28);
            btnRefresh.FlatStyle = FlatStyle.Flat;
            btnRefresh.FlatAppearance.BorderColor = Color.FromArgb(200, 200, 200);
            btnRefresh.BackColor = Color.White;
            btnRefresh.Click += delegate { RefreshAll(); };
            Controls.Add(btnRefresh);

            lblDetails = new Label();
            lblDetails.Text = "";
            lblDetails.Font = new Font("Consolas", 9.5F);
            lblDetails.ForeColor = Color.FromArgb(80, 80, 80);
            lblDetails.AutoSize = false;
            lblDetails.Size = new Size(532, 104);
            lblDetails.Location = new Point(24, 166);
            Controls.Add(lblDetails);

            btnInternet = MakeButton();
            btnInternet.Text = "Internet Mode\r\nDHCP (Automatic)";
            btnInternet.Location = new Point(24, 280);
            btnInternet.Click += delegate { StartSwitch("dhcp"); };
            Controls.Add(btnInternet);

            btnLan = MakeButton();
            btnLan.Text = "LAN Mode\r\n" + settings.LanIp + "/" + settings.LanPrefix;
            btnLan.Location = new Point(298, 280);
            btnLan.Click += delegate { StartSwitch("lan"); };
            Controls.Add(btnLan);

            lblFooter = new Label();
            lblFooter.Text = "Tip: right-click the taskbar icon and choose \"Pin to taskbar\" for one-click access.";
            lblFooter.Font = new Font("Segoe UI", 8F);
            lblFooter.ForeColor = Color.FromArgb(140, 140, 140);
            lblFooter.AutoSize = false;
            lblFooter.Size = new Size(532, 56);
            lblFooter.Location = new Point(24, 370);
            Controls.Add(lblFooter);

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 2000;
            timer.Tick += delegate { RefreshAll(); };
            timer.Start();

            RefreshAll();
        }

        private Button MakeButton()
        {
            Button b = new Button();
            b.Size = new Size(258, 76);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = Color.FromArgb(45, 45, 48);
            b.ForeColor = Color.White;
            b.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
            b.Cursor = Cursors.Hand;
            b.TabStop = false;
            return b;
        }

        private void RefreshAll()
        {
            if (busy) return;
            List<AdapterInfo> fresh = NetOps.GetAdapters();
            adapters = fresh;

            if (ComboNeedsRebuild(fresh))
            {
                rebuilding = true;
                cmbAdapter.Items.Clear();
                if (fresh.Count == 0)
                {
                    cmbAdapter.Items.Add("No Ethernet adapter detected");
                    cmbAdapter.Enabled = false;
                    selectedName = null;
                }
                else
                {
                    cmbAdapter.Enabled = true;
                    foreach (AdapterInfo a in fresh) cmbAdapter.Items.Add(a);
                    int idx = FindAdapterIndex(fresh, selectedName);
                    if (idx < 0) idx = 0;
                    cmbAdapter.SelectedIndex = idx;
                    selectedName = fresh[idx].Name;
                }
                rebuilding = false;
            }

            UpdateStatusFrom(fresh);
        }

        private bool ComboNeedsRebuild(List<AdapterInfo> fresh)
        {
            if (fresh.Count == 0)
            {
                return !(cmbAdapter.Items.Count == 1 && cmbAdapter.Items[0] is string);
            }
            if (cmbAdapter.Items.Count != fresh.Count) return true;
            for (int i = 0; i < fresh.Count; i++)
            {
                AdapterInfo item = cmbAdapter.Items[i] as AdapterInfo;
                if (item == null || item.Name != fresh[i].Name) return true;
            }
            return false;
        }

        private static int FindAdapterIndex(List<AdapterInfo> list, string name)
        {
            if (name != null)
            {
                for (int i = 0; i < list.Count; i++)
                    if (list[i].Name == name) return i;
            }
            return -1;
        }

        private void UpdateStatusFrom(List<AdapterInfo> list)
        {
            AdapterInfo a = null;
            if (selectedName != null)
            {
                foreach (AdapterInfo x in list)
                    if (x.Name == selectedName) { a = x; break; }
            }
            if (a == null && list.Count > 0) a = list[0];

            if (a == null)
            {
                lblMode.Text = "No Adapter";
                lblMode.ForeColor = Color.FromArgb(185, 28, 28);
                lblDetails.Text = "No physical Ethernet adapter was detected.\r\nConnect a USB or PCI Ethernet adapter and press Refresh.";
                btnInternet.Enabled = false;
                btnLan.Enabled = false;
                return;
            }

            btnInternet.Enabled = !busy;
            btnLan.Enabled = !busy;

            bool lan = (!a.Dhcp && a.Ip == settings.LanIp);
            bool apipa = a.Ip.StartsWith("169.254.");

            if (!a.LinkUp)
            {
                lblMode.Text = "Cable Disconnected";
                lblMode.ForeColor = Color.FromArgb(185, 28, 28);
            }
            else if (lan)
            {
                lblMode.Text = "LAN-to-LAN";
                lblMode.ForeColor = Color.FromArgb(180, 83, 9);
            }
            else if (a.Dhcp && a.Ip != "" && !apipa)
            {
                lblMode.Text = "Internet (DHCP)";
                lblMode.ForeColor = Color.FromArgb(21, 128, 61);
            }
            else
            {
                lblMode.Text = "No Connection";
                lblMode.ForeColor = Color.FromArgb(185, 28, 28);
            }

            string link = a.LinkUp ? "Connected" : "Disconnected";
            if (a.Speed > 0) link += " (" + FormatSpeed(a.Speed) + ")";
            string dns = a.Dns;
            if (dns.Length > 58) dns = dns.Substring(0, 55) + "...";

            lblDetails.Text =
                "Link     : " + link + "\r\n" +
                "IP       : " + (a.Ip == "" ? "-" : a.Ip) + "\r\n" +
                "Gateway  : " + (a.Gateway == "" ? "-" : a.Gateway) + "\r\n" +
                "DNS      : " + (dns == "" ? "-" : dns);

            btnInternet.BackColor = a.Dhcp ? Color.FromArgb(21, 128, 61) : Color.FromArgb(45, 45, 48);
            btnLan.BackColor = lan ? Color.FromArgb(180, 83, 9) : Color.FromArgb(45, 45, 48);
        }

        private void StartSwitch(string mode)
        {
            if (busy) return;
            AdapterInfo a = GetSelectedAdapter();
            if (a == null)
            {
                MessageBox.Show(this, "No Ethernet adapter is selected.", "LAN Switch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            busy = true;
            btnInternet.Enabled = false;
            btnLan.Enabled = false;
            btnRefresh.Enabled = false;
            btnAuto.Enabled = false;
            cmbAdapter.Enabled = false;
            lblFooter.Text = "Applying settings...";

            string adapterName = a.Name;
            Thread t = new Thread(delegate() { DoSwitch(adapterName, mode); });
            t.IsBackground = true;
            t.Start();
        }

        private void DoSwitch(string adapterName, string mode)
        {
            int code = NetOps.Switch(adapterName, mode);
            try
            {
                this.BeginInvoke(new MethodInvoker(delegate()
                {
                    busy = false;
                    btnRefresh.Enabled = true;
                    btnAuto.Enabled = true;
                    cmbAdapter.Enabled = true;
                    RefreshAll();
                    AdapterInfo a = GetSelectedAdapter();
                    bool noLease = string.Equals(mode, "dhcp", StringComparison.OrdinalIgnoreCase) && a != null &&
                                   (a.Ip == "" || a.Ip.StartsWith("169.254."));
                    lblFooter.Text = noLease
                        ? "DHCP is enabled, but no IP address was obtained. Check the Ethernet cable and router."
                        : "Tip: right-click the taskbar icon and choose \"Pin to taskbar\" for one-click access.";
                    if (code != 0)
                        MessageBox.Show(this, "The switch command failed. See the log for details:\r\n" + NetOps.LogPath,
                            "LAN Switch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }));
            }
            catch { }
        }

        private void AutoDetect()
        {
            if (busy) return;
            AdapterInfo a = GetSelectedAdapter();
            if (a == null)
            {
                MessageBox.Show(this, "No Ethernet adapter is selected.", "LAN Switch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!a.LinkUp)
            {
                MessageBox.Show(this, "The Ethernet cable is not connected. Plug the cable in and try again.",
                    "LAN Switch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            busy = true;
            btnInternet.Enabled = false;
            btnLan.Enabled = false;
            btnRefresh.Enabled = false;
            btnAuto.Enabled = false;
            cmbAdapter.Enabled = false;
            lblFooter.Text = "Detecting the available network...";

            string adapterName = a.Name;
            Thread t = new Thread(delegate() { DoAuto(adapterName); });
            t.IsBackground = true;
            t.Start();
        }

        private void DoAuto(string adapterName)
        {
            int code = NetOps.Auto(adapterName);
            AdapterInfo a = null;
            foreach (AdapterInfo x in NetOps.GetAdapters())
                if (x.Name == adapterName) { a = x; break; }

            bool internet = a != null && a.Dhcp && a.Ip != "" && !a.Ip.StartsWith("169.254.");
            string result;
            if (code != 0)
                result = "Auto: switching failed. See the log for details.";
            else if (internet)
                result = "Auto: DHCP server found - Internet mode is active.";
            else
                result = "Auto: no DHCP server found - LAN mode is active.";

            try
            {
                this.BeginInvoke(new MethodInvoker(delegate()
                {
                    busy = false;
                    btnRefresh.Enabled = true;
                    btnAuto.Enabled = true;
                    cmbAdapter.Enabled = true;
                    RefreshAll();
                    lblFooter.Text = result;
                    if (code != 0)
                        MessageBox.Show(this, "The switch command failed. See the log for details:\r\n" + NetOps.LogPath,
                            "LAN Switch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }));
            }
            catch { }
        }

        private AdapterInfo GetSelectedAdapter()
        {
            if (selectedName != null)
            {
                foreach (AdapterInfo a in adapters)
                    if (a.Name == selectedName) return a;
            }
            return adapters.Count > 0 ? adapters[0] : null;
        }

        private void OpenSettings()
        {
            using (SettingsForm f = new SettingsForm(settings))
            {
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    settings = f.Settings;
                    settings.Save();
                    btnLan.Text = "LAN Mode\r\n" + settings.LanIp + "/" + settings.LanPrefix;
                    RefreshAll();
                }
            }
        }

        private static string FormatSpeed(long bitsPerSecond)
        {
            if (bitsPerSecond >= 1000000000L) return (bitsPerSecond / 1000000000.0).ToString("0.#") + " Gbps";
            if (bitsPerSecond >= 1000000L) return (bitsPerSecond / 1000000.0).ToString("0.#") + " Mbps";
            return (bitsPerSecond / 1000.0).ToString("0.#") + " Kbps";
        }
    }

    public class SettingsForm : Form
    {
        public AppSettings Settings;
        private TextBox txtIp;
        private TextBox txtPrefix;

        public SettingsForm(AppSettings current)
        {
            Settings = new AppSettings();
            Settings.LanIp = current.LanIp;
            Settings.LanPrefix = current.LanPrefix;

            Text = "LAN Switch Settings";
            ClientSize = new Size(340, 175);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            Font = new Font("Segoe UI", 9F);

            Label lbl1 = new Label();
            lbl1.Text = "Static IPv4 address:";
            lbl1.AutoSize = true;
            lbl1.Location = new Point(18, 22);
            Controls.Add(lbl1);

            txtIp = new TextBox();
            txtIp.Text = current.LanIp;
            txtIp.Location = new Point(170, 19);
            txtIp.Width = 150;
            Controls.Add(txtIp);

            Label lbl2 = new Label();
            lbl2.Text = "Prefix length (1-32):";
            lbl2.AutoSize = true;
            lbl2.Location = new Point(18, 60);
            Controls.Add(lbl2);

            txtPrefix = new TextBox();
            txtPrefix.Text = current.LanPrefix.ToString();
            txtPrefix.Location = new Point(170, 57);
            txtPrefix.Width = 150;
            Controls.Add(txtPrefix);

            Label hint = new Label();
            hint.Text = "Example: 192.168.10.2 with prefix 24 (255.255.255.0).";
            hint.ForeColor = Color.Gray;
            hint.AutoSize = false;
            hint.Location = new Point(18, 92);
            hint.Size = new Size(304, 20);
            Controls.Add(hint);

            Button btnOk = new Button();
            btnOk.Text = "Save";
            btnOk.Location = new Point(170, 128);
            btnOk.Size = new Size(72, 28);
            btnOk.Click += delegate
            {
                IPAddress parsed;
                int prefix;
                if (!IPAddress.TryParse(txtIp.Text.Trim(), out parsed) ||
                    parsed.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    MessageBox.Show(this, "Enter a valid IPv4 address.", "LAN Switch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (!int.TryParse(txtPrefix.Text.Trim(), out prefix) || prefix < 1 || prefix > 32)
                {
                    MessageBox.Show(this, "Enter a prefix length between 1 and 32.", "LAN Switch", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                Settings.LanIp = txtIp.Text.Trim();
                Settings.LanPrefix = prefix;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(btnOk);

            Button btnCancel = new Button();
            btnCancel.Text = "Cancel";
            btnCancel.Location = new Point(250, 128);
            btnCancel.Size = new Size(72, 28);
            btnCancel.DialogResult = DialogResult.Cancel;
            Controls.Add(btnCancel);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }
    }
}
