using System;
using System.Collections.Generic;

namespace Nova.Framework.UI
{
    /// <summary>
    /// 配置窗口互斥、关闭后恢复、附属窗口的打开和关闭，以及阻止打开窗口的条件。
    /// </summary>
    public sealed class UIWindowRelation
    {
        public IReadOnlyList<string> CloseOnShow { get; set; } = Array.Empty<string>();
        /// <summary>为 null 时沿用 CloseOnShow。显式空列表表示关闭时不自动恢复。</summary>
        public IReadOnlyList<string> ReopenOnClose { get; set; }
        public IReadOnlyList<string> AttachChildren { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> CloseChildren { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> BlockOpenBy { get; set; } = Array.Empty<string>();

        public UIWindowRelation()
        {
        }

        public UIWindowRelation(
            IEnumerable<string> closeOnShow = null,
            IEnumerable<string> reopenOnClose = null,
            IEnumerable<string> attachChildren = null,
            IEnumerable<string> closeChildren = null,
            IEnumerable<string> blockOpenBy = null)
        {
            CloseOnShow = ToList(closeOnShow);
            ReopenOnClose = reopenOnClose == null ? null : ToList(reopenOnClose);
            AttachChildren = ToList(attachChildren);
            CloseChildren = ToList(closeChildren);
            BlockOpenBy = ToList(blockOpenBy);
        }

        private static IReadOnlyList<string> ToList(IEnumerable<string> values)
        {
            if (values == null) return Array.Empty<string>();
            var list = new List<string>();
            foreach (var value in values)
                if (!string.IsNullOrWhiteSpace(value)) list.Add(value);
            return list;
        }
    }
}
