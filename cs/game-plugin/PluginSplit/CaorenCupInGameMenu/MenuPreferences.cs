using System.Text.Json;
using CaorenCup.Contracts;

namespace CaorenCup.Features.InGameMenu;

public sealed record MenuPreference(int Transparency = 10, int Volume = 100,
    RandomDescriptionMode RandomDescription = RandomDescriptionMode.Detailed);

/// <summary>菜单偏好适配器。正式运行由 Core 保存；旧数据保留并受迁移冲突保护。</summary>
public sealed class MenuPreferences
{
    private readonly Dictionary<string, MenuPreference> _values;
    private readonly string? _path;
    private readonly bool _useCore;
    private string? _readError;
    private ICaorenCupPreferences? _importedInto;

    public MenuPreferences(string? path = null, bool useCore = false)
    {
        _path = path == null ? null : Path.GetFullPath(path);
        _useCore = useCore;
        _values = path != null ? Read(path) : new();
    }
    private Dictionary<string, MenuPreference> Read(string path)
    {
        try
        {
            var values = JsonSerializer.Deserialize<Dictionary<string, MenuPreference>>(File.ReadAllText(path))
                ?? throw new JsonException("偏好文件不是有效对象。");
            if (values.Any(pair => pair.Value == null)) throw new JsonException("偏好记录包含 null。");
            return values;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _readError = ex.Message;
            // 保留坏文件，避免个人偏好损坏导致整个菜单插件无法加载。
            Console.WriteLine("[草台杯] 个人偏好读取失败，本次使用默认值；原文件未删除：" + ex.Message);
            return new();
        }
    }
    public MenuPreference Get(string steamId)
    {
        if (_useCore && CaorenCupPreferencesAccess.TryGet() is { } core)
        {
            var value = core.Get(steamId);
            return new MenuPreference(value.Transparency, value.Volume, value.RandomDescription);
        }
        var stored = _values.GetValueOrDefault(steamId) ?? new MenuPreference();
        return new MenuPreference(Math.Clamp(stored.Transparency, 0, 100), Math.Clamp(stored.Volume, 0, 100),
            Enum.IsDefined(stored.RandomDescription) ? stored.RandomDescription : RandomDescriptionMode.Detailed);
    }
    public void Set(string steamId, int? transparency = null, int? volume = null)
    {
        if (_useCore)
        {
            var core = CaorenCupPreferencesAccess.TryGet() ?? throw new IOException("Core 个人偏好服务不可用。");
            EnsureImported(core);
            core.Set(steamId, transparency, volume);
            return;
        }
        var old = Get(steamId);
        SaveLocal(steamId, old with
        {
            Transparency = Math.Clamp(transparency ?? old.Transparency, 0, 100),
            Volume = Math.Clamp(volume ?? old.Volume, 0, 100)
        });
    }
    public void SetRandomDescription(string steamId, RandomDescriptionMode mode)
    {
        if (_useCore)
        {
            if (CaorenCupPreferencesAccess.TryGet() is not IRandomDescriptionPreferences core)
                throw new IOException("Core 随机乱斗设置服务不可用。");
            if (core is ICaorenCupPreferences shared) EnsureImported(shared);
            core.SetRandomDescription(steamId, mode);
            return;
        }
        SaveLocal(steamId, Get(steamId) with { RandomDescription = mode });
    }
    private void SaveLocal(string steamId, MenuPreference preference)
    {
        if (_path == null)
        {
            _values[steamId] = preference;
            return;
        }
        if (_readError != null) throw new IOException("禁止覆盖不可读的偏好文件：" + _readError);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        // 每次覆盖前保留前一份，运行数据不进入仓库。
        if (File.Exists(_path)) File.Copy(_path, _path + ".bak", true);
        var temp = _path + ".tmp";
        var next = new Dictionary<string, MenuPreference>(_values) { [steamId] = preference };
        File.WriteAllText(temp, JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, _path, true);
        _values[steamId] = preference;
    }
    public void EnsureImported(ICaorenCupPreferences core)
    {
        if (ReferenceEquals(_importedInto, core)) return;
        if (_readError != null) throw new IOException("旧菜单偏好不可读，迁移已停止：" + _readError);
        if (_path != null && File.Exists(_path))
            File.Copy(_path, _path + ".bak-migration-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff"));
        core.ImportLegacy(_values.ToDictionary(pair => pair.Key, pair => new CaorenCupPreference(pair.Value.Transparency, pair.Value.Volume)));
        _importedInto = core;
    }
}
