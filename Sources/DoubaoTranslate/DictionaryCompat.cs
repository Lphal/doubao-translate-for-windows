using System.Collections.Generic;
namespace DoubaoTranslate
{
 internal static class DictionaryCompat { public static TValue GetValueOrDefault<TKey,TValue>(this Dictionary<TKey,TValue> dictionary, TKey key) => dictionary.TryGetValue(key, out var value) ? value : default!; }
}
