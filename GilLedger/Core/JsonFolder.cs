using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace GilLedger.Core;

/// <summary>
/// A folder of small JSON files, one per name. Two game clients on this PC share the plugin's folder, so what
/// belongs to one run or one character has a file of its own, written only by the client that has it: one file for
/// all of them would have each client write its older copy over the other's. A file that can't be read or written
/// is said (<c>problem</c>) and gone without. Pure (System.IO only), so it's tested.
/// </summary>
public sealed class JsonFolder<T> where T : class
{
    private readonly string folder;
    private readonly Action<Exception, string> problem;

    public JsonFolder(string folder, Action<Exception, string> problem)
    {
        this.folder = folder;
        this.problem = problem;
    }

    private string PathOf(string name) => Path.Combine(folder, name + ".json");

    /// <summary>There's a file for it (readable or not).</summary>
    public bool Has(string name) => File.Exists(PathOf(name));

    /// <summary>What's kept under this name, or null.</summary>
    public T? Get(string name)
    {
        try
        {
            return Has(name) ? JsonSerializer.Deserialize<T>(File.ReadAllText(PathOf(name))) : null;
        }
        catch (Exception ex)
        {
            problem(ex, $"couldn't read {name}.json");
            return null;
        }
    }

    /// <summary>There's a file for it, but what's in it is no use (empty or cut short: the power went as it was written).</summary>
    public bool Damaged(string name)
    {
        try
        {
            return Has(name) && JsonSerializer.Deserialize<T>(File.ReadAllText(PathOf(name))) == null;
        }
        catch (JsonException)
        {
            return true;
        }
        catch (Exception)
        {
            // Not readable just now (in use, say): it may well be whole.
            return false;
        }
    }

    /// <summary>The names kept, the one written last first.</summary>
    public IReadOnlyList<string> Names()
    {
        try
        {
            var files = new DirectoryInfo(folder);
            if (!files.Exists) return Array.Empty<string>();
            var found = files.GetFiles("*.json");
            Array.Sort(found, (a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
            return Array.ConvertAll(found, f => Path.GetFileNameWithoutExtension(f.Name));
        }
        catch (Exception ex)
        {
            problem(ex, "couldn't look through its folder");
            return Array.Empty<string>();
        }
    }

    public void Put(string name, T value) => Write(name, JsonSerializer.Serialize(value));

    /// <summary>Writes a value made into JSON already (<see cref="Put"/>'s, on another thread).</summary>
    public void Write(string name, string json)
    {
        try
        {
            Directory.CreateDirectory(folder);
            // Whole or not at all: written beside it and onto the disk itself (a power cut loses what Windows still
            // holds in memory), then put in its place.
            var temp = $"{PathOf(name)}.{Environment.ProcessId}.tmp";
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write))
            {
                file.Write(Encoding.UTF8.GetBytes(json));
                file.Flush(true);
            }
            File.Move(temp, PathOf(name), true);
        }
        catch (Exception ex)
        {
            problem(ex, $"couldn't write {name}.json");
        }
    }

    public void Remove(string name)
    {
        try
        {
            if (Has(name)) File.Delete(PathOf(name));
        }
        catch (Exception ex)
        {
            problem(ex, $"couldn't delete {name}.json");
        }
    }
}
