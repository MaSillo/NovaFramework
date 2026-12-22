using System;
using System.Collections.Generic;
using System.Globalization;
using Nova.Core.DI;
using Nova.Core.Logging;
using Nova.Framework.Events;

namespace Nova.Framework.Services
{
    /// <summary>语言枚举。</summary>
    public enum Language
    {
        ChineseSimplified = 0,
        ChineseTraditional = 1,
        English = 2,
        Japanese = 3,
        Korean = 4,
        Thai = 5,
        Vietnamese = 6,
        Indonesian = 7,
        Arabic = 8,
        Hindi = 9,
        Spanish = 10,
        Portuguese = 11,
        Russian = 12,
        German = 13,
        French = 14,
        Italian = 15,
        Turkish = 16,
    }

    /// <summary>
    /// 多语言服务。
    ///
    /// 语言表和格式化约定
    /// 1. 国内外语言 ID 冲突（CH vs ZH）→ 用枚举，不用 int。
    /// 2. 硬编码文本 → 强制走 Key，缺失时返回 key 本身并告警，绝不返回空串。
    /// 3. 占位符顺序错乱 → 用命名占位符 {name} 而非 %s。
    /// 4. 时区插值（%Time%）→ 提供 TimeZone 参数。
    /// 5. 阿拉伯语 RTL → 暴露 IsRightToLeft 供 UI 布局使用。
    /// </summary>
    public interface ILangService : Nova.Core.Contracts.ITextLookup
    {
        Language Current { get; }

        /// <summary>切换语言，会派发 LangChanged 事件。</summary>
        void SetLanguage(Language language);

        /// <summary>带时区的日期格式化。</summary>
        string FormatTime(string key, DateTime utcTime, params (string Key, object Value)[] args);

        /// <summary>是否为亚洲语言（部分字体需要特殊适配）。</summary>
        bool IsCjk { get; }

        /// <summary>已注册的 key 数量，供诊断。</summary>
        int KeyCount { get; }

        /// <summary>批量装载某语言的文本。</summary>
        void Load(Language language, IEnumerable<System.Collections.Generic.KeyValuePair<string, string>> entries);

        /// <summary>从 JSON 装载（{"key":"value", ...}）。</summary>
        void LoadJson(Language language, string json);
    }

    [Service("lang", After = new[] { "eventBus" })]
    public sealed class LangService : ILangService, IDisposable
    {
        private readonly Dictionary<string, string> _current = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<Language, Dictionary<string, string>> _byLanguage =
            new Dictionary<Language, Dictionary<string, string>>();

        private readonly HashSet<string> _missing = new HashSet<string>(StringComparer.Ordinal);
        private readonly IEventBus _events;

        public LangService(IEventBus events = null) => _events = events;

        [GameApi("当前语言；只读，切换请用 SetLanguage", Stability = ApiStability.Stable)]
        public Language Current { get; private set; } = Language.ChineseSimplified;

        public int KeyCount => _current.Count;

        public bool IsRightToLeft => Current == Language.Arabic;

        public bool IsCjk => Current == Language.ChineseSimplified
                             || Current == Language.ChineseTraditional
                             || Current == Language.Japanese
                             || Current == Language.Korean;

        /// <summary>缺失 key 清单，供 CI / AI 检查漏翻。</summary>
        public IReadOnlyCollection<string> MissingKeys => _missing;

        // ── 数据装载 ─────────────────────────────────────────

        /// <summary>批量装载某语言的文本（key → value）。</summary>
        [GameApi("批量装载某语言的文本表；同一语言重复调用会覆盖已有键",
            Stability = ApiStability.Stable)]
        public void Load(Language language, IEnumerable<KeyValuePair<string, string>> entries)
        {
            if (!_byLanguage.TryGetValue(language, out var table))
            {
                table = new Dictionary<string, string>(StringComparer.Ordinal);
                _byLanguage[language] = table;
            }

            var count = 0;

            foreach (var kv in entries)
            {
                if (string.IsNullOrEmpty(kv.Key)) continue;

                table[kv.Key] = kv.Value ?? "";
                count++;
            }

            NovaLog.Info(LogChannel.Business, "lang.loaded",
                new[]
                {
                    new LogField("language", language.ToString()),
                    new LogField("keys", count),
                    new LogField("total", table.Count),
                });

            // 若装载的是当前语言，立即重建索引
            if (language == Current) RebuildIndex();
        }

        /// <summary>从 JSON 装载。格式：{"key":"value", ...}</summary>
        public void LoadJson(Language language, string json)
        {
            var entries = ParseFlatJson(json);

            Load(language, entries);
        }

        [GameApi("切换当前语言；会派发 GameEvents.LangChanged，UI 据此刷新",
            Stability = ApiStability.Stable)]
        public void SetLanguage(Language language)
        {
            if (Current == language) return;

            Current = language;
            RebuildIndex();

            _events?.Publish(new GameEvents.LangChanged((int)language, KeyCount));

            NovaLog.Info(LogChannel.Business, "lang.changed",
                new[]
                {
                    new LogField("language", language.ToString()),
                    new LogField("keys", KeyCount),
                });
        }

        private void RebuildIndex()
        {
            _current.Clear();

            if (_byLanguage.TryGetValue(Current, out var table))
            {
                foreach (var kv in table) _current[kv.Key] = kv.Value;
            }

            // 缺失项回落到简体中文，避免整界面空白
            if (_byLanguage.TryGetValue(Language.ChineseSimplified, out var fallback))
            {
                foreach (var kv in fallback)
                    if (!_current.ContainsKey(kv.Key)) _current[kv.Key] = kv.Value;
            }
        }

        // ── 取值 ─────────────────────────────────────────────

        [GameApi("按 key 取文本；缺键时返回 key 本身而不是空串，便于发现漏翻",
            Stability = ApiStability.Stable)]
        public string Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";

            if (_current.TryGetValue(key, out var value)) return value;

            ReportMissing(key);

            // 返回 key 本身而非空串：界面至少能看出哪里漏翻，而不是一片空白。
            return key;
        }

        public string Get(string key, params (string Key, object Value)[] args)
        {
            var template = Get(key);

            if (args == null || args.Length == 0) return template;

            return Replace(template, args);
        }

        public string FormatTime(string key, DateTime utcTime, params (string Key, object Value)[] args)
        {
            var template = Get(key);
            var local = utcTime.ToLocalTime();

            var all = new List<(string, object)>
            {
                ("date", local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                ("time", local.ToString("HH:mm", CultureInfo.InvariantCulture)),
                ("datetime", local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
            };

            if (args != null) all.AddRange(args);

            return Replace(template, all.ToArray());
        }

        private static string Replace(string template, (string Key, object Value)[] args)
        {
            var result = template;

            foreach (var (name, value) in args)
            {
                if (string.IsNullOrEmpty(name)) continue;
                result = result.Replace("{" + name + "}", value?.ToString() ?? "");
            }

            return result;
        }

        private void ReportMissing(string key)
        {
            if (!_missing.Add(key)) return; // 同一个 key 只报一次

            NovaLog.Warn(LogChannel.Business, "lang.missing",
                new[]
                {
                    new LogField("key", key),
                    new LogField("language", Current.ToString()),
                });
        }

        // ── JSON 解析（扁平对象，避免引入第三方库） ──────────

        private static List<KeyValuePair<string, string>> ParseFlatJson(string json)
        {
            var result = new List<KeyValuePair<string, string>>();

            if (string.IsNullOrEmpty(json)) return result;

            var i = 0;
            var length = json.Length;

            while (i < length)
            {
                // 找 key 起始引号
                var keyStart = json.IndexOf('"', i);
                if (keyStart < 0) break;

                var keyEnd = FindStringEnd(json, keyStart + 1);
                if (keyEnd < 0) break;

                var key = Unescape(json.Substring(keyStart + 1, keyEnd - keyStart - 1));

                var colon = json.IndexOf(':', keyEnd);
                if (colon < 0) break;

                var valueStart = json.IndexOf('"', colon);
                if (valueStart < 0) break;

                var valueEnd = FindStringEnd(json, valueStart + 1);
                if (valueEnd < 0) break;

                var value = Unescape(json.Substring(valueStart + 1, valueEnd - valueStart - 1));

                result.Add(new KeyValuePair<string, string>(key, value));

                i = valueEnd + 1;
            }

            return result;
        }

        private static int FindStringEnd(string json, int from)
        {
            for (var i = from; i < json.Length; i++)
            {
                if (json[i] == '\\') { i++; continue; }
                if (json[i] == '"') return i;
            }

            return -1;
        }

        private static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;

            return s.Replace("\\n", "\n")
                    .Replace("\\r", "\r")
                    .Replace("\\t", "\t")
                    .Replace("\\\"", "\"")
                    .Replace("\\\\", "\\");
        }

        public void Dispose()
        {
            _current.Clear();
            _byLanguage.Clear();
            _missing.Clear();
        }
    }

    /// <summary>
    /// 多语言 key 常量。
    /// 集中定义常用键，让编译器检查引用的常量名。
    /// </summary>
    public static class LangKeys
    {
        public const string CommonOk = "common.ok";
        public const string CommonCancel = "common.cancel";
        public const string CommonYes = "common.yes";
        public const string CommonNo = "common.no";
        public const string CommonClose = "common.close";
        public const string CommonLoading = "common.loading";

        public const string ErrorNetwork = "error.network";
        public const string ErrorUnknown = "error.unknown";

        public const string RewardTitle = "reward.title";
    }
}
