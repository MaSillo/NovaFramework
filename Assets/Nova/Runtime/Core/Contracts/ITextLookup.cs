namespace Nova.Core.Contracts
{
    /// <summary>面向显示组件的只读文本契约。语言表管理与切换由业务支撑层负责。</summary>
    public interface ITextLookup
    {
        string Get(string key);
        string Get(string key, params (string Key, object Value)[] args);
        bool IsRightToLeft { get; }
    }
}
