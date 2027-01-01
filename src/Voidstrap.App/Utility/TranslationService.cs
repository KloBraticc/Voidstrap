using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Threading;

namespace Voidstrap.Utility
{
    public static partial class TranslationService
    {
        private const int BatchCount = 48;
        private const int BatchChars = 4000;
        private const int NumberVariants = 3;
        private const int GatherMilliseconds = 40;
        private const int PauseMilliseconds = 30000;

        private static readonly string UserFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        private static readonly HttpClient _httpClient = VpnHttpClient.Create(TimeSpan.FromSeconds(20));
        private static string CachePath => Path.Combine(Paths.Initialized ? Paths.Cache : Paths.Temp, "Translations.json");

        private static readonly ConcurrentDictionary<string, byte> _communityLoaded = new();

        private static ConcurrentDictionary<string, ConcurrentDictionary<string, string>> _cache = new();
        private static readonly ConcurrentDictionary<string, string> _sources = new();
        private static readonly ConcurrentDictionary<string, byte> _pending = new();
        private static readonly ConcurrentDictionary<string, HashSet<string>> _variants = new();
        private static readonly ConcurrentQueue<(string Text, string TargetLang)> _queue = new();
        private static readonly SemaphoreSlim _net = new SemaphoreSlim(6, 6);

        private static bool _initialized;
        private static readonly object CacheGate = new();
        private static volatile bool _cacheLoaded;
        private static int _processing;
        private static DispatcherTimer? _saveTimer;

        public static void Initialize()
        {
            if (_initialized)
                return;
            _initialized = true;

            _ = Task.Run(EnsureCacheLoaded);

            try
            {
                Application.Current?.Dispatcher.BeginInvoke(
                    new Action(() =>
                    {
                        _saveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(4) };
                        _saveTimer.Tick += OnSaveTimerTick;
                    })
                );
            }
            catch { }
        }

        public static void Shutdown()
        {
            var timer = _saveTimer;
            _saveTimer = null;
            if (timer != null)
            {
                try
                {
                    timer.Stop();
                    timer.Tick -= OnSaveTimerTick;
                }
                catch { }
            }
            SaveCacheBlocking();
        }

        private static void OnSaveTimerTick(object? sender, EventArgs e)
        {
            _saveTimer?.Stop();
            SaveCache();
        }

        private static string Key(string lang, string text) => lang + "\x01" + text;

        public static bool TryGetCached(string text, string targetLanguage, out string translated)
        {
            EnsureCacheLoaded();
            string? known = Find(NormalizeLang(targetLanguage), text);
            translated = known ?? text;
            return known != null;
        }

        private static string? Find(string lang, string text)
        {
            if (!_cache.TryGetValue(lang, out var bucket))
                return null;
            if (bucket.TryGetValue(text, out string? known))
                return known;
            string shared = HideNumbers(text, out List<string> numbers);
            return numbers.Count > 0 && bucket.TryGetValue(shared, out known) ? ShowNumbers(known, numbers) : null;
        }

        [GeneratedRegex(@"[0-9]+(?:[.,:][0-9]+)*")]
        private static partial Regex NumberRegex { get; }

        private static string HideNumbers(string text, out List<string> numbers)
        {
            List<string> found = [];
            numbers = found;
            if (text.Contains('{'))
                return text;
            return NumberRegex.Replace(
                text,
                match =>
                {
                    found.Add(match.Value);
                    return $"{{{found.Count - 1}}}";
                }
            );
        }

        private static string ShowNumbers(string text, List<string> numbers)
        {
            for (int i = 0; i < numbers.Count; i++)
                text = text.Replace($"{{{i}}}", numbers[i], StringComparison.Ordinal);
            return text;
        }

        private static string ChooseRequest(string lang, string text)
        {
            string shared = HideNumbers(text, out List<string> numbers);
            if (numbers.Count == 0)
                return text;
            HashSet<string> variants = _variants.GetOrAdd(Key(lang, shared), _ => []);
            lock (variants)
            {
                if (variants.Count < NumberVariants)
                    variants.Add(text);
                return variants.Contains(text) ? text : shared;
            }
        }

        public static string Translate(string text, string targetLanguage)
        {
            if (string.IsNullOrWhiteSpace(text))
                return text;
            targetLanguage = NormalizeLang(targetLanguage);
            if (string.IsNullOrEmpty(targetLanguage) || targetLanguage == "en")
                return text;
            if (LooksLikeUrl(text) || LooksLikeName(text) || !ContainsTranslatableText(text))
                return text;

            if (!_initialized)
                Initialize();
            EnsureCacheLoaded();

            if (Find(targetLanguage, text) is { } known)
                return known;

            string request = ChooseRequest(targetLanguage, text);
            if (_pending.TryAdd(Key(targetLanguage, request), 0))
            {
                _queue.Enqueue((request, targetLanguage));
                StartProcessor();
            }

            return text;
        }

        public static bool TryGetOriginal(string? text, string targetLanguage, out string original)
        {
            original = "";
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            EnsureCacheLoaded();
            string lang = NormalizeLang(targetLanguage);
            if (_sources.TryGetValue(Key(lang, text), out string? source))
            {
                original = source;
                return true;
            }
            string shared = HideNumbers(text, out List<string> numbers);
            if (numbers.Count == 0 || !_sources.TryGetValue(Key(lang, shared), out source))
            {
                return false;
            }
            original = ShowNumbers(source, numbers);
            return true;
        }

        private static string Store(string lang, ConcurrentDictionary<string, string> bucket, string source, string translated)
        {
            translated = KeepFixedParts(source, translated);
            bucket[source] = translated;
            if (translated != source)
                _sources.TryAdd(Key(lang, translated), source);
            return translated;
        }

        [GeneratedRegex(@"\{[^{}]*\}|\|\s*\*.*", RegexOptions.Singleline)]
        private static partial Regex FixedPartRegex { get; }

        private static string KeepFixedParts(string source, string translated)
        {
            if (!FixedPartRegex.IsMatch(source))
                return translated;
            string[] expected = FindFixedParts(source);
            string[] found = FindFixedParts(translated);
            if (expected.Length == 1 && found.Length == 1)
                return translated.Replace(found[0], expected[0], StringComparison.Ordinal);
            return expected.SequenceEqual(found) ? translated : source;
        }

        private static string[] FindFixedParts(string text) =>
            [.. FixedPartRegex.Matches(text).Select(match => match.Value).Order(StringComparer.Ordinal)];

        private static bool LooksLikeUrl(string text)
        {
            return text.Contains("://", StringComparison.OrdinalIgnoreCase)
                || text.Contains("www.", StringComparison.OrdinalIgnoreCase)
                || text.Contains(".com", StringComparison.OrdinalIgnoreCase)
                || text.Contains(".net", StringComparison.OrdinalIgnoreCase)
                || text.Contains(".org", StringComparison.OrdinalIgnoreCase)
                || text.Contains(".gg", StringComparison.OrdinalIgnoreCase);
        }

        private static bool LooksLikeName(string text)
        {
            return text[0] is '#' or '@' && !text.Any(char.IsWhiteSpace)
                || Path.IsPathFullyQualified(text)
                || UserFolder.Length > 0 && text.Contains(UserFolder, StringComparison.OrdinalIgnoreCase);
        }

        private static bool ContainsTranslatableText(string text)
        {
            bool containsLetter = false;
            for (int index = 0; index < text.Length; index++)
            {
                UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(text, index);
                if (category == UnicodeCategory.PrivateUse)
                {
                    return false;
                }
                if (
                    category
                    is UnicodeCategory.UppercaseLetter
                        or UnicodeCategory.LowercaseLetter
                        or UnicodeCategory.TitlecaseLetter
                        or UnicodeCategory.ModifierLetter
                        or UnicodeCategory.OtherLetter
                )
                {
                    containsLetter = true;
                }
                if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
                {
                    index++;
                }
            }
            return containsLetter;
        }

        private static string NormalizeLang(string lang)
        {
            if (string.IsNullOrWhiteSpace(lang))
                return "";
            switch (lang)
            {
                case "nil":
                    return "";
                case "en-US":
                    return "en";
                case "es-ES":
                    return "es";
                case "pt-BR":
                    return "pt";
                case "sv-SE":
                    return "sv";
                case "fil":
                    return "tl";
                case "zh-CN":
                    return "zh-CN";
                case "zh-TW":
                    return "zh-TW";
            }
            int dash = lang.IndexOf('-');
            if (dash > 0 && !lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return lang.Substring(0, dash);
            return lang;
        }

        private static void StartProcessor()
        {
            if (Interlocked.CompareExchange(ref _processing, 1, 0) != 0)
                return;
            _ = Task.Run(ProcessQueueAsync);
        }

        private static async Task ProcessQueueAsync()
        {
            try
            {
                while (!_queue.IsEmpty)
                {
                    await Task.Delay(GatherMilliseconds).ConfigureAwait(false);

                    var byLang = new Dictionary<string, List<string>>();
                    int taken = 0;
                    while (taken < BatchCount * 6 && _queue.TryDequeue(out var item))
                    {
                        if (!byLang.TryGetValue(item.TargetLang, out var list))
                            byLang[item.TargetLang] = list = new List<string>();
                        list.Add(item.Text);
                        taken++;
                    }

                    if (taken == 0)
                        break;

                    foreach (string lang in byLang.Keys)
                        EnsureCommunityLoaded(lang);

                    var jobs = new List<Task>();
                    foreach (var kv in byLang)
                        foreach (var chunk in Chunk(kv.Value))
                            jobs.Add(TranslateChunkAsync(chunk, kv.Key));

                    await Task.WhenAll(jobs).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("TranslationService::ProcessQueue", "The translation queue could not be processed: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _processing, 0);
                if (!_queue.IsEmpty)
                    StartProcessor();
            }
        }

        private static IEnumerable<List<string>> Chunk(List<string> texts)
        {
            var current = new List<string>();
            int chars = 0;

            foreach (string text in texts)
            {
                if (current.Count > 0 && (current.Count >= BatchCount || chars + text.Length > BatchChars))
                {
                    yield return current;
                    current = new List<string>();
                    chars = 0;
                }
                current.Add(text);
                chars += text.Length;
            }

            if (current.Count > 0)
                yield return current;
        }

        private static async Task TranslateChunkAsync(List<string> texts, string lang)
        {
            var bucket = _cache.GetOrAdd(lang, _ => new ConcurrentDictionary<string, string>());
            var need = texts.Where(t => !bucket.ContainsKey(t)).Distinct().ToList();

            bool any = false;
            bool stored = false;

            try
            {
                if (need.Count > 0)
                {
                    string?[] results = await TranslateBatchAsync(need, lang).ConfigureAwait(false);
                    for (int i = 0; i < need.Count; i++)
                    {
                        string? translated = results[i];
                        if (string.IsNullOrEmpty(translated))
                            continue;

                        stored = true;
                        any |= Store(lang, bucket, need[i], translated) != need[i];
                    }
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("TranslationService::TranslateChunk", "A batch of texts could not be translated: " + ex.Message);
            }
            finally
            {
                foreach (string text in texts)
                    _pending.TryRemove(Key(lang, text), out _);
            }

            if (stored)
                QueueSave();
            if (any)
                LiveLanguageRefresher.TranslateOpenWindows();
        }

        private static long _pausedUntilTicks;

        private static bool IsPaused => Environment.TickCount64 < Volatile.Read(ref _pausedUntilTicks);

        private static void Pause(string logIdent, Exception ex)
        {
            Volatile.Write(ref _pausedUntilTicks, Environment.TickCount64 + PauseMilliseconds);
            string reason = Connectivity.IsConnectionFailure(ex) ? "Offline" : ex.Message;
            App.Logger.WriteWarning(logIdent, $"Pausing translation requests for {PauseMilliseconds / 1000} seconds: {reason}");
        }

        private static async Task<string?[]> TranslateBatchAsync(List<string> texts, string targetLanguage)
        {
            const string LOG_IDENT = "TranslationService::TranslateBatch";

            await _net.WaitAsync().ConfigureAwait(false);
            try
            {
                if (IsPaused)
                    return new string?[texts.Count];

                string url = $"https://translate.googleapis.com/translate_a/t?client=gtx&sl=auto&tl={Uri.EscapeDataString(targetLanguage)}";

                var form = new List<KeyValuePair<string, string>>(texts.Count);
                foreach (string text in texts)
                    form.Add(new KeyValuePair<string, string>("q", text));

                using var content = new FormUrlEncodedContent(form);
                using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                string body = await Http.ReadStringBoundedAsync(response.Content, 4 * 1024 * 1024, CancellationToken.None)
                    .ConfigureAwait(false);
                if (ParseBatch(body, texts.Count) is { } parsed)
                    return parsed;

                App.Logger.WriteWarning(LOG_IDENT, $"Unexpected batch shape for {texts.Count} entries, falling back");
            }
            catch (Exception ex)
            {
                Pause(LOG_IDENT, ex);
                return new string?[texts.Count];
            }
            finally
            {
                _net.Release();
            }

            return await Task.WhenAll(texts.Select(text => TranslateOneAsync(text, targetLanguage))).ConfigureAwait(false);
        }

        private static string?[]? ParseBatch(string json, int expected)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Array)
                    return null;

                if (expected == 1 && root.GetArrayLength() >= 1 && root[0].ValueKind == JsonValueKind.String)
                    return new[] { root[0].GetString() };

                if (root.GetArrayLength() != expected)
                    return null;

                var results = new string?[expected];
                int index = 0;
                foreach (var element in root.EnumerateArray())
                {
                    if (element.ValueKind == JsonValueKind.String)
                        results[index] = element.GetString();
                    else if (
                        element.ValueKind == JsonValueKind.Array
                        && element.GetArrayLength() > 0
                        && element[0].ValueKind == JsonValueKind.String
                    )
                        results[index] = element[0].GetString();
                    else
                        return null;
                    index++;
                }
                return results;
            }
            catch
            {
                return null;
            }
        }

        private static async Task<string?> TranslateOneAsync(string text, string targetLanguage)
        {
            await _net.WaitAsync().ConfigureAwait(false);
            try
            {
                if (IsPaused)
                    return null;

                string url =
                    $"https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl={Uri.EscapeDataString(targetLanguage)}&dt=t&q={Uri.EscapeDataString(text)}";
                string response = await Http.GetStringBoundedAsync(_httpClient, url, maxBytes: 1024 * 1024).ConfigureAwait(false);

                using var doc = JsonDocument.Parse(response);
                var segments = doc.RootElement[0];
                var builder = new StringBuilder();
                foreach (var item in segments.EnumerateArray())
                {
                    if (item.GetArrayLength() > 0 && item[0].ValueKind == JsonValueKind.String)
                        builder.Append(item[0].GetString());
                }
                return builder.ToString();
            }
            catch (Exception ex)
            {
                Pause("TranslationService::TranslateOneAsync", ex);
                return null;
            }
            finally
            {
                _net.Release();
            }
        }

        private static void EnsureCacheLoaded()
        {
            if (_cacheLoaded)
                return;
            lock (CacheGate)
            {
                if (_cacheLoaded)
                    return;
                LoadCache();
                _cacheLoaded = true;
            }
        }

        private static void LoadCache()
        {
            string cachePath = CachePath;
            if (!File.Exists(cachePath))
                return;
            try
            {
                var dict = JsonFile.Deserialize<Dictionary<string, Dictionary<string, string>>>(cachePath, JsonOptions.Tolerant);
                if (dict != null)
                {
                    var rebuilt = new ConcurrentDictionary<string, ConcurrentDictionary<string, string>>();
                    foreach (var outer in dict)
                    {
                        var bucket = rebuilt[outer.Key] = new ConcurrentDictionary<string, string>();
                        foreach (var pair in outer.Value)
                            if (!string.IsNullOrEmpty(pair.Value) && pair.Value != pair.Key)
                                Store(outer.Key, bucket, pair.Key, pair.Value);
                    }
                    _cache = rebuilt;
                }
            }
            catch
            {
                _cache = new();
            }
        }

        private static void QueueSave()
        {
            try
            {
                Application.Current?.Dispatcher.BeginInvoke(
                    new Action(() =>
                    {
                        _saveTimer?.Stop();
                        _saveTimer?.Start();
                    })
                );
            }
            catch
            {
                SaveCache();
            }
        }

        private static int _saving;

        private static void SaveCache()
        {
            if (!_cacheLoaded || Interlocked.CompareExchange(ref _saving, 1, 0) != 0)
                return;

            var snapshot = _cache.ToDictionary(k => k.Key, v => v.Value.ToDictionary(ik => ik.Key, iv => iv.Value));

            _ = Task.Run(() =>
            {
                try
                {
                    string cachePath = CachePath;
                    string directory = Path.GetDirectoryName(cachePath)!;
                    if (!Directory.Exists(directory))
                        Directory.CreateDirectory(directory);

                    JsonFile.SerializeAtomic(cachePath, snapshot);
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _saving, 0);
                }
            });
        }

        private static void SaveCacheBlocking()
        {
            if (!_cacheLoaded)
                return;
            try
            {
                string cachePath = CachePath;
                string directory = Path.GetDirectoryName(cachePath)!;
                if (!Directory.Exists(directory))
                    Directory.CreateDirectory(directory);

                var snapshot = _cache.ToDictionary(k => k.Key, v => v.Value.ToDictionary(ik => ik.Key, iv => iv.Value));
                JsonFile.SerializeAtomic(cachePath, snapshot);
            }
            catch { }
        }

        private static void EnsureCommunityLoaded(string lang)
        {
            if (string.IsNullOrEmpty(lang) || lang == "en")
                return;
            if (!_communityLoaded.TryAdd(lang, 0))
                return;
            LoadCommunityLanguage(lang);
        }

        public static void ReloadCommunityTranslations()
        {
            foreach (string lang in _communityLoaded.Keys.ToArray())
            {
                _communityLoaded.TryRemove(lang, out _);
                EnsureCommunityLoaded(lang);
            }
        }

        private static void LoadCommunityLanguage(string lang)
        {
            try
            {
                string path = RemoteData.TranslationsPath;
                if (!Paths.Initialized || !File.Exists(path))
                    return;
                EnsureCacheLoaded();

                using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using JsonDocument document = JsonDocument.Parse(stream);
                if (!document.RootElement.TryGetProperty(lang, out JsonElement entries) || entries.ValueKind != JsonValueKind.Object)
                    return;

                var bucket = _cache.GetOrAdd(lang, _ => new ConcurrentDictionary<string, string>());
                bool any = false;
                foreach (JsonProperty entry in entries.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.String)
                        continue;
                    string src = entry.Name;
                    string tr = entry.Value.GetString() ?? "";
                    if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(tr))
                        continue;
                    if (!bucket.ContainsKey(src))
                    {
                        Store(lang, bucket, src, tr);
                        any = true;
                    }
                }

                if (any)
                {
                    QueueSave();
                    try
                    {
                        Voidstrap.UI.LiveLanguageRefresher.TranslateOpenWindows();
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                App.Logger.WriteWarning("TranslationService::LoadCommunityLanguage", "The community translations could not be loaded: " + ex.Message);
            }
        }

        public static readonly Dictionary<string, string> AvailableLanguages = new()
        {
            { "af", "Afrikaans" },
            { "sq", "Albanian" },
            { "am", "Amharic" },
            { "ar", "Arabic" },
            { "hy", "Armenian" },
            { "az", "Azerbaijani" },
            { "eu", "Basque" },
            { "be", "Belarusian" },
            { "bn", "Bengali" },
            { "bs", "Bosnian" },
            { "bg", "Bulgarian" },
            { "ca", "Catalan" },
            { "ceb", "Cebuano" },
            { "ny", "Chichewa" },
            { "zh-CN", "Chinese (Simplified)" },
            { "zh-TW", "Chinese (Traditional)" },
            { "co", "Corsican" },
            { "hr", "Croatian" },
            { "cs", "Czech" },
            { "da", "Danish" },
            { "nl", "Dutch" },
            { "en", "English" },
            { "eo", "Esperanto" },
            { "et", "Estonian" },
            { "tl", "Filipino" },
            { "fi", "Finnish" },
            { "fr", "French" },
            { "fy", "Frisian" },
            { "gl", "Galician" },
            { "ka", "Georgian" },
            { "de", "German" },
            { "el", "Greek" },
            { "gu", "Gujarati" },
            { "ht", "Haitian Creole" },
            { "ha", "Hausa" },
            { "haw", "Hawaiian" },
            { "iw", "Hebrew" },
            { "hi", "Hindi" },
            { "hmn", "Hmong" },
            { "hu", "Hungarian" },
            { "is", "Icelandic" },
            { "ig", "Igbo" },
            { "id", "Indonesian" },
            { "ga", "Irish" },
            { "it", "Italian" },
            { "ja", "Japanese" },
            { "jw", "Javanese" },
            { "kn", "Kannada" },
            { "kk", "Kazakh" },
            { "km", "Khmer" },
            { "ko", "Korean" },
            { "ku", "Kurdish (Kurmanji)" },
            { "ky", "Kyrgyz" },
            { "lo", "Lao" },
            { "la", "Latin" },
            { "lv", "Latvian" },
            { "lt", "Lithuanian" },
            { "lb", "Luxembourgish" },
            { "mk", "Macedonian" },
            { "mg", "Malagasy" },
            { "ms", "Malay" },
            { "ml", "Malayalam" },
            { "mt", "Maltese" },
            { "mi", "Maori" },
            { "mr", "Marathi" },
            { "mn", "Mongolian" },
            { "my", "Myanmar (Burmese)" },
            { "ne", "Nepali" },
            { "no", "Norwegian" },
            { "or", "Odia" },
            { "ps", "Pashto" },
            { "fa", "Persian" },
            { "pl", "Polish" },
            { "pt", "Portuguese" },
            { "pa", "Punjabi" },
            { "ro", "Romanian" },
            { "ru", "Russian" },
            { "rw", "Kinyarwanda" },
            { "sm", "Samoan" },
            { "gd", "Scots Gaelic" },
            { "sr", "Serbian" },
            { "st", "Sesotho" },
            { "sn", "Shona" },
            { "sd", "Sindhi" },
            { "si", "Sinhala" },
            { "sk", "Slovak" },
            { "sl", "Slovenian" },
            { "so", "Somali" },
            { "es", "Spanish" },
            { "su", "Sundanese" },
            { "sw", "Swahili" },
            { "sv", "Swedish" },
            { "tg", "Tajik" },
            { "ta", "Tamil" },
            { "te", "Telugu" },
            { "tt", "Tatar" },
            { "th", "Thai" },
            { "tr", "Turkish" },
            { "tk", "Turkmen" },
            { "uk", "Ukrainian" },
            { "ur", "Urdu" },
            { "ug", "Uyghur" },
            { "uz", "Uzbek" },
            { "vi", "Vietnamese" },
            { "cy", "Welsh" },
            { "xh", "Xhosa" },
            { "yi", "Yiddish" },
            { "yo", "Yoruba" },
            { "zu", "Zulu" },
        };
    }
}
