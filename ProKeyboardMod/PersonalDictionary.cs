using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ProKeyboardMod;

public sealed class PersonalDictionaryData
{
    public Dictionary<string, int> Words { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, Dictionary<string, int>> Bigrams { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Thread-safe, cross-platform persistent personal unigram and bigram store.
/// </summary>
public sealed class PersonalDictionary
{
    private readonly object _sync = new();
    private readonly string _filePath;
    private PersonalDictionaryData _data = new();

    public PersonalDictionary(string filePath)
    {
        _filePath = filePath;
        Load();
    }

    public static string SanitizeWord(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        Span<char> buf = stackalloc char[Math.Min(raw.Length, 64)];
        int n = 0;
        foreach (char c in raw)
        {
            char lc = char.ToLowerInvariant(c);
            if (lc >= 'a' && lc <= 'z' && n < buf.Length)
                buf[n++] = lc;
        }
        return n > 0 ? new string(buf[..n]) : string.Empty;
    }

    public void LearnWord(string? rawWord, string? rawPrevWord = null, bool persist = true)
    {
        string word = SanitizeWord(rawWord);
        if (word.Length < 2) return;
        string prev = SanitizeWord(rawPrevWord);

        lock (_sync)
        {
            _data.Words[word] = _data.Words.GetValueOrDefault(word) + 1;
            if (prev.Length >= 2)
            {
                if (!_data.Bigrams.TryGetValue(prev, out var nextMap))
                {
                    nextMap = new Dictionary<string, int>(StringComparer.Ordinal);
                    _data.Bigrams[prev] = nextMap;
                }
                nextMap[word] = nextMap.GetValueOrDefault(word) + 1;
            }
            if (persist) SaveUnlocked();
        }
    }

    public int GetWordCount(string word)
    {
        lock (_sync)
        {
            return _data.Words.GetValueOrDefault(word);
        }
    }

    public int GetBigramCount(string prevWord, string word)
    {
        if (string.IsNullOrEmpty(prevWord)) return 0;
        lock (_sync)
        {
            return _data.Bigrams.TryGetValue(prevWord, out var m) ? m.GetValueOrDefault(word) : 0;
        }
    }

    public List<string> GetTopLearnedWordsStartingWith(string prefix, int max = 4)
    {
        lock (_sync)
        {
            return _data.Words
                .Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal))
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key.Length)
                .Take(max)
                .Select(kv => kv.Key)
                .ToList();
        }
    }

    public List<string> GetAllLearnedWords()
    {
        lock (_sync)
        {
            return _data.Words.Keys.ToList();
        }
    }

    public void Clear(bool persist = true)
    {
        lock (_sync)
        {
            _data = new PersonalDictionaryData();
            if (persist) SaveUnlocked();
        }
    }

    public void Load()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(_filePath)) return;
                string json = File.ReadAllText(_filePath);
                var parsed = JsonSerializer.Deserialize<PersonalDictionaryData>(json);
                if (parsed != null)
                {
                    _data = new PersonalDictionaryData
                    {
                        Words = new Dictionary<string, int>(parsed.Words, StringComparer.Ordinal),
                        Bigrams = parsed.Bigrams.ToDictionary(
                            kv => kv.Key,
                            kv => new Dictionary<string, int>(kv.Value, StringComparer.Ordinal),
                            StringComparer.Ordinal),
                    };
                }
            }
            catch
            {
                // Keep empty dictionary if corrupt
            }
        }
    }

    public void Save()
    {
        lock (_sync) SaveUnlocked();
    }

    private void SaveUnlocked()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = _filePath + ".tmp";
            string json = JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = false });
            File.WriteAllText(tmp, json);
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch
        {
            // Non-fatal in case disk is read-only
        }
    }
}
