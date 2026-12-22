using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Bootstrap;
using Nova.Core.Logging;
using UnityEngine;

namespace Nova.Framework.Services
{
    /// <summary>
    /// 启动步骤：从 Resources 装载语言表。
    ///
    /// 为什么放在 Resources 而不是 CDN Bundle：
    /// 语言表是**启动即需要**的小体积文本（每种语言几 KB），
    /// 界面第一帧就要用。若放进 CDN 包，弱网下会先出现一屏 key 名再被替换，
    /// 体验比不加载还差。Resources 随包内置、无需网络、无需解包，正合适。
    ///
    /// 命名约定：<c>Resources/NovaLang/lang_{枚举名小写}.json</c>，
    /// 例如 <c>lang_zh.json</c>（ChineseSimplified）、<c>lang_en.json</c>、
    /// <c>lang_ar.json</c>。新增语言只需放文件，不用改代码。
    ///
    /// 本步失败不阻断启动：缺表时 LangService 会返回 key 本身并告警，
    /// 界面仍可显示（只是能看到漏翻的 key），这比黑屏好。
    /// </summary>
    public sealed class LangBootStep : IBootStep
    {
        /// <summary>语言表所在的 Resources 子目录。</summary>
        public const string ResourceFolder = "NovaLang/";

        private readonly Language _defaultLanguage;

        public LangBootStep(Language defaultLanguage = Language.ChineseSimplified)
            => _defaultLanguage = defaultLanguage;

        /// <summary>
        /// 枚举 → 文件语言码。
        ///
        /// 为什么不直接用枚举名：文件名应该用**行业通行的语言码**（zh / en / ar），
        /// 翻译团队和外部工具链认的是语言码，不是 C# 枚举名。
        /// 早先直接 ToLower 枚举名得到 lang_chinesesimplified，与存放的 lang_zh.json
        /// 对不上，结果一张表都装不进来——启动日志里只有 table_missing。
        ///
        /// 新增语言：这张表加一行 + 放一个 json，不用改任何逻辑。
        /// </summary>
        private static string FileCode(Language language)
        {
            switch (language)
            {
                case Language.ChineseSimplified: return "zh";
                case Language.ChineseTraditional: return "zh_hant";
                case Language.English: return "en";
                case Language.Japanese: return "ja";
                case Language.Korean: return "ko";
                case Language.Thai: return "th";
                case Language.Vietnamese: return "vi";
                case Language.Indonesian: return "id";
                case Language.Arabic: return "ar";
                case Language.Hindi: return "hi";
                case Language.Spanish: return "es";
                case Language.Portuguese: return "pt";
                case Language.Russian: return "ru";
                case Language.German: return "de";
                case Language.French: return "fr";
                case Language.Italian: return "it";
                case Language.Turkish: return "tr";
                default: return language.ToString().ToLowerInvariant();
            }
        }

        public string Name => "lang.load";

        /// <summary>
        /// 必须晚于 ServiceAutoRegisterBootStep（Asset 阶段注册 lang 服务），
        /// 早于 UiBootStep（界面第一帧就要文本）。
        /// </summary>
        public BootStage Stage => BootStage.Network;

        public BootPolicy Policy => BootPolicy.Continue;

        public UniTask RunAsync(BootContext ctx, CancellationToken ct)
        {
            if (!ctx.TryResolve<ILangService>(out var lang) || lang == null)
            {
                NovaLog.Warn(LogChannel.Business, "lang.boot.no_service", null);
                return UniTask.CompletedTask;
            }

            var loadedLanguages = 0;
            var loadedKeys = 0;
            var missing = 0;

            foreach (Language language in Enum.GetValues(typeof(Language)))
            {
                var assetName = "lang_" + FileCode(language);
                var asset = Resources.Load<TextAsset>(ResourceFolder + assetName);

                if (asset == null)
                {
                    // 只有默认语言缺失才算问题：其它语言是可选内容。
                    if (language == _defaultLanguage)
                    {
                        missing++;
                        NovaLog.Warn(LogChannel.Business, "lang.boot.table_missing",
                            new[]
                            {
                                new LogField("language", language.ToString()),
                                new LogField("path", ResourceFolder + assetName),
                            });
                    }

                    continue;
                }

                try
                {
                    lang.LoadJson(language, asset.text);
                    loadedLanguages++;
                }
                catch (Exception ex)
                {
                    NovaLog.Error(LogChannel.Business, "lang.boot.parse_failed",
                        new[]
                        {
                            new LogField("language", language.ToString()),
                            new LogField("error", ex.GetType().Name + ":" + ex.Message),
                        });
                }
            }

            loadedKeys = lang.KeyCount;

            lang.SetLanguage(_defaultLanguage);

            ctx.Log.Write(new LogEntry(LogLevel.Info, LogChannel.Business, "lang.boot.ready",
                new[]
                {
                    new LogField("languages", loadedLanguages),
                    new LogField("keys", loadedKeys),
                    new LogField("current", lang.Current.ToString()),
                    new LogField("rtl", lang.IsRightToLeft),
                    new LogField("cjk", lang.IsCjk),
                    new LogField("missingDefault", missing),
                },
                null, null, null));

            return UniTask.CompletedTask;
        }
    }
}