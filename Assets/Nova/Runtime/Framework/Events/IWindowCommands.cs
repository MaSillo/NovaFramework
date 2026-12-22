namespace Nova.Framework.Events
{
    /// <summary>提交窗口意图的端口。接受请求不表示窗口已显示，生命周期通过 GameEvents 广播。</summary>
    public interface IWindowCommands
    {
        bool TryOpen(string moduleName);
        void Close(string moduleName);
    }
}
