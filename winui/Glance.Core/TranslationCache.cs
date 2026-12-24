using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Glance.Core;

/// <summary>Bounded, process-local cache. Keys include translation settings and input.</summary>
public sealed class TranslationCache<T>(int capacity = 128, TimeSpan? lifetime = null)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (T Value, DateTimeOffset Expires)> _items = new();
    private readonly Queue<string> _order = new();
    private readonly TimeSpan _lifetime = lifetime ?? TimeSpan.FromMinutes(15);

    public static string Key(string kind, ReadOnlySpan<byte> input, TranslatorSettings settings)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { kind, settings })));
        hash.AppendData(input);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public bool TryGet(string key, out T value)
    {
        lock (_gate)
        {
            if (_items.TryGetValue(key, out var entry) && entry.Expires > DateTimeOffset.UtcNow)
            {
                value = entry.Value;
                return true;
            }
            value = default!;
            return false;
        }
    }

    public void Put(string key, T value)
    {
        lock (_gate)
        {
            if (capacity <= 0) return;
            if (!_items.ContainsKey(key))
            {
                while (_items.Count >= capacity) _items.Remove(_order.Dequeue());
                _order.Enqueue(key);
            }
            _items[key] = (value, DateTimeOffset.UtcNow + _lifetime);
        }
    }
}
