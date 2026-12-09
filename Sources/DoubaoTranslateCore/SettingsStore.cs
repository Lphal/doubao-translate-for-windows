using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DoubaoTranslateCore;

/// <summary>
/// 替代 UserDefaults 的键值存储：所有值保存在一个 JSON 文件里，也可以不落盘（测试用）。
/// 键名与 Mac 版使用的 UserDefaults 键名保持一致。
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonDocumentOptions DocumentOptions = new() { AllowTrailingCommas = true };

    private static readonly JsonSerializerOptions FileOptions = new() { WriteIndented = true };

    private readonly object gate = new();
    private readonly string? path;
    private JsonObject root;

    private SettingsStore(string? path, JsonObject root)
    {
        this.path = path;
        this.root = root;
    }

    public string? Path => path;

    public static SettingsStore CreateFileStore(string path)
    {
        var root = new JsonObject();
        if (File.Exists(path))
        {
            try
            {
                using var stream = File.OpenRead(path);
                if (JsonNode.Parse(stream, documentOptions: DocumentOptions) is JsonObject existing)
                {
                    root = existing;
                }
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
            {
                // 配置损坏或暂时不可读时从空配置开始，不中断启动。
            }
        }
        return new SettingsStore(path, root);
    }

    public static SettingsStore CreateInMemoryStore() => new(null, new JsonObject());

    public string? GetString(string key)
    {
        lock (gate)
        {
            return root[key] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
        }
    }

    /// <summary>传 null 表示删除该键（对应 <c>UserDefaults.set(nil, forKey:)</c>）。</summary>
    public void SetString(string key, string? value)
    {
        lock (gate)
        {
            if (value is null)
            {
                root.Remove(key);
            }
            else
            {
                root[key] = value;
            }
            Save();
        }
    }

    /// <summary>未设置过时返回 null，用来区分“未设置”与“设为 false”。</summary>
    public bool? GetBool(string key)
    {
        lock (gate)
        {
            return root[key] is JsonValue value && value.TryGetValue(out bool flag) ? flag : null;
        }
    }

    public void SetBool(string key, bool value)
    {
        lock (gate)
        {
            root[key] = value;
            Save();
        }
    }

    public int? GetInt(string key)
    {
        lock (gate)
        {
            return root[key] is JsonValue value && value.TryGetValue(out int number) ? number : null;
        }
    }

    public void SetInt(string key, int value)
    {
        lock (gate)
        {
            root[key] = value;
            Save();
        }
    }

    private void Save()
    {
        if (path is null)
        {
            return;
        }

        try
        {
            var directory = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            var temporaryPath = path + ".tmp";
            File.WriteAllText(temporaryPath, root.ToJsonString(FileOptions));
            if (File.Exists(path))
                File.Replace(temporaryPath, path, null);
            else
                File.Move(temporaryPath, path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 写入失败时保留内存中的值，下次写入会再尝试。
        }
    }
}
