using System.Text.Json;
using System.Text.Json.Nodes;
using ControllerClient.ViewModels;

namespace ControllerClient.Services;

public static class SettingsStore
{
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CAN", "AudioClient");
    private static string FilePath => Path.Combine(DirectoryPath, "settings.json");
    // 每次 new SettingsViewModel 都会 Load；系统凭据库只在进程里读一次（读失败也记下，不反复重试），保存时同步更新
    private static (bool Loaded, string? Password, string? Error) _remembered;

    public static void Load(SettingsViewModel model)
    {
        var path = File.Exists(FilePath) ? FilePath : Path.Combine(VoiceBridge.Root, "controller", "radio_settings.json");
        if (!File.Exists(path)) { model.MarkSaved(); return; }
        try
        {
            var json = JsonNode.Parse(File.ReadAllText(path))!;
            model.NetworkId = (string?)json["last_username"] ?? "";
            model.RememberPassword = (bool?)json["remember_password"] ?? false;
            var host = (string?)json["mumble_host"] ?? SettingsViewModel.DefaultServerHost;
            if (host is "hjdczy.top" or "audio.airwaysn.org") host = SettingsViewModel.DefaultServerHost;
            // 不开调试端点时只加载 CAN 自己的服务器（例如服务器列表里选的杭州），其余一律用默认
            if (model.ShowServerEndpoints || SettingsViewModel.IsOfficialServer(host))
            {
                model.ServerHost = host;
                model.ServerPort = (int?)json["mumble_port"] ?? SettingsViewModel.DefaultServerPort;
            }
            model.IpFamily = SettingsViewModel.NormalizeIpFamily((string?)json["ip_family"]);
            model.OutputVolume = 20 * Math.Log10(Math.Max(1, (double?)json["speaker_volume"] ?? 100) / 100);
            model.InputDeviceName = (string?)json["input_name"] ?? "系统默认";
            model.HeadsetDeviceName = (string?)json["output_name"] ?? "系统默认";
            model.SpeakerDeviceName = (string?)json["speaker_name"] ?? "系统默认";
            model.DisableAudioEffects = !((bool?)json["mic_denoise"] ?? true);
            // Python 版 radio_settings.json 里也是这个键，迁移过来直接能用
            if (json["mic_calibration"] is JsonObject calibration) model.MicCalibration = (JsonObject)calibration.DeepClone();
            model.PttBindings = json["ptt_bindings"]?.Deserialize<JsonElement[]>() ??
                [JsonSerializer.SerializeToElement(new { kind = "keyboard", key = (string?)json["ptt_key"] ?? "v" })];
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException)
        { model.StatusText = "配置读取失败：" + ex.Message; }
        if (model.RememberPassword) LoadPassword(model);
        model.MarkSaved();
    }

    private static void LoadPassword(SettingsViewModel model)
    {
        if (!_remembered.Loaded)
        {
            try { _remembered = (true, CredentialStore.Read(), null); }
            catch (IOException)
            {
                _remembered = (true, null, "系统凭据库不可用，请重新输入密码。");
                AppLog.Info("系统凭据库不可用，未读取已记住的密码");
            }
        }
        if (_remembered.Error is { } error)
        {
            model.RememberPassword = false;
            model.StatusText = error;
            return;
        }
        // 没存过，或是别的电脑 / 别的用户存的（已作废）
        if (_remembered.Password is null) model.RememberPassword = false;
        else model.Password = _remembered.Password;
    }

    public static void Save(SettingsViewModel model)
    {
        if (string.IsNullOrWhiteSpace(model.ServerHost) || model.ServerPort is < 1 or > 65535)
            throw new InvalidOperationException("请填写正确的语音服务器地址和端口。");
        Directory.CreateDirectory(DirectoryPath);
        SavePassword(model);
        var data = new { last_username = model.NetworkId, remember_password = model.RememberPassword, mumble_host = model.ServerHost, mumble_port = model.ServerPort,
            ip_family = SettingsViewModel.NormalizeIpFamily(model.IpFamily),
            speaker_volume = 100 * Math.Pow(10, model.OutputVolume / 20), mic_denoise = !model.DisableAudioEffects,
            input_name = model.InputDeviceName, output_name = model.HeadsetDeviceName, speaker_name = model.SpeakerDeviceName,
            ptt_bindings = model.PttBindings, mic_calibration = model.MicCalibration };
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(FilePath + ".tmp", FilePath, overwrite: true);
        AppLog.Info("设置已保存");
        model.MarkSaved();
    }

    /// <summary>勾选时把密码存进本机系统凭据库，否则删掉。凭据库不可用时只在本次会话里用，不退回明文。</summary>
    private static void SavePassword(SettingsViewModel model)
    {
        var password = model.RememberPassword && !string.IsNullOrEmpty(model.Password) ? model.Password : null;
        if (_remembered is { Loaded: true, Error: null } && _remembered.Password == password) return;
        try
        {
            CredentialStore.Save(password);
            _remembered = (true, password, null);
        }
        catch (IOException)
        {
            _remembered = default;
            model.RememberPassword = false;
            model.StatusText = password is null ? "未能删除已记住的密码。" : "系统凭据库不可用，密码未保存，仅本次使用。";
            AppLog.Info("系统凭据库不可用，未能更新已记住的密码");
        }
    }
}
