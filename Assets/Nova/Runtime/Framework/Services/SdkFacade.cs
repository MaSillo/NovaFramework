using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.DI;
using Nova.Core.Logging;

namespace Nova.Framework.Services
{
    /// <summary>平台 SDK 操作结果。</summary>
    public enum SdkResult
    {
        Success = 0,

        /// <summary>用户主动取消。</summary>
        Cancelled = 1,

        /// <summary>平台不支持该能力（如 PC 上无法拉起支付）。</summary>
        NotSupported = 2,

        /// <summary>网络问题。</summary>
        NetworkError = 3,

        /// <summary>其他失败。</summary>
        Failed = 4,
    }

    public readonly struct SdkResponse
    {
        public SdkResponse(SdkResult result, string message = null, string payload = null)
        {
            Result = result;
            Message = message;
            Payload = payload;
        }

        public readonly SdkResult Result;
        public readonly string Message;
        public readonly string Payload;

        public bool IsSuccess => Result == SdkResult.Success;

        public static SdkResponse Ok(string payload = null) => new SdkResponse(SdkResult.Success, null, payload);
        public static SdkResponse Fail(SdkResult r, string msg) => new SdkResponse(r, msg);
    }

    /// <summary>
    /// 平台 SDK 统一门面。
    ///
    /// 核心约束：**业务代码不直接调用平台 SDK**。
    /// 原因：
    /// 1. 平台差异（iOS/Android/微信/HUAWEI）散落在业务里就没法测
    /// 2. 无法在 Editor 里跑（没有原生 SDK）
    /// 3. 换渠道要改业务代码
    ///
    /// 所以这里全部走接口，Editor 下用 <see cref="MockSdkFacade"/>。
    /// </summary>
    public interface ISdkFacade
    {
        /// <summary>SDK 是否已初始化。</summary>
        bool IsInitialized { get; }

        /// <summary>初始化 SDK（登录前调用）。</summary>
        UniTask<SdkResponse> InitializeAsync(CancellationToken ct = default);

        /// <summary>登录。返回平台凭证，由业务送去服务端校验。</summary>
        UniTask<SdkResponse> LoginAsync(CancellationToken ct = default);

        /// <summary>登出。</summary>
        UniTask<SdkResponse> LogoutAsync(CancellationToken ct = default);

        /// <summary>拉起支付。参数由业务组装（商品 id、金额、订单号）。</summary>
        UniTask<SdkResponse> PayAsync(PayRequest request, CancellationToken ct = default);

        /// <summary>展示激励视频广告。成功时 payload 为广告平台回调数据。</summary>
        UniTask<SdkResponse> ShowRewardedAdAsync(string placementId, CancellationToken ct = default);

        /// <summary>分享。</summary>
        UniTask<SdkResponse> ShareAsync(ShareRequest request, CancellationToken ct = default);

        /// <summary>平台能力是否可用（如 PC 上没有支付）。</summary>
        bool IsSupported(SdkFeature feature);
    }

    public enum SdkFeature
    {
        Login = 0,
        Pay = 1,
        RewardedAd = 2,
        Share = 3,
    }

    public readonly struct PayRequest
    {
        public PayRequest(string productId, string orderId, decimal amount, string currency = "CNY")
        {
            ProductId = productId;
            OrderId = orderId;
            Amount = amount;
            Currency = currency;
        }

        public readonly string ProductId;
        public readonly string OrderId;
        public readonly decimal Amount;
        public readonly string Currency;
    }

    public sealed class ShareRequest
    {
        public string Title;
        public string Description;
        public string Link;
        public string ImageUrl;
    }

    /// <summary>
    /// Editor / 无 SDK 环境下的空实现。
    ///
    /// 存在的意义：让业务代码在任何环境下都能编译并跑通流程，
    /// 不会因为"没有原生 SDK"导致整个界面起不来。
    /// 所有操作返回 NotSupported，业务可据此走降级路径。
    /// </summary>
    [Service("sdk")]
    public sealed class MockSdkFacade : ISdkFacade
    {
        public bool IsInitialized { get; private set; }

        /// <summary>模拟登录返回的凭证。</summary>
        public string MockToken { get; set; } = "mock-token";

        public UniTask<SdkResponse> InitializeAsync(CancellationToken ct = default)
        {
            IsInitialized = true;

            NovaLog.Info(LogChannel.Business, "sdk.mock.initialized");

            return UniTask.FromResult(SdkResponse.Ok());
        }

        public UniTask<SdkResponse> LoginAsync(CancellationToken ct = default)
        {
            NovaLog.Info(LogChannel.Business, "sdk.mock.login");
            return UniTask.FromResult(SdkResponse.Ok(MockToken));
        }

        public UniTask<SdkResponse> LogoutAsync(CancellationToken ct = default)
            => UniTask.FromResult(SdkResponse.Ok());

        public UniTask<SdkResponse> PayAsync(PayRequest request, CancellationToken ct = default)
        {
            NovaLog.Warn(LogChannel.Business, "sdk.mock.pay_unsupported",
                new[] { new LogField("productId", request.ProductId) });

            return UniTask.FromResult(SdkResponse.Fail(SdkResult.NotSupported, "Editor 环境不支持支付"));
        }

        public UniTask<SdkResponse> ShowRewardedAdAsync(string placementId, CancellationToken ct = default)
            => UniTask.FromResult(SdkResponse.Fail(SdkResult.NotSupported, "Editor 环境不支持广告"));

        public UniTask<SdkResponse> ShareAsync(ShareRequest request, CancellationToken ct = default)
            => UniTask.FromResult(SdkResponse.Fail(SdkResult.NotSupported, "Editor 环境不支持分享"));

        public bool IsSupported(SdkFeature feature) => feature == SdkFeature.Login;
    }

    /// <summary>
    /// 埋点上报。
    ///
    /// 设计要点：**上报失败绝不能影响业务**。
    /// 所以接口全部返回 void，内部吞异常并只记日志。
    /// </summary>
    public interface IAnalyticsService
    {
        /// <summary>上报一个事件。</summary>
        void Track(string eventName, params (string Key, object Value)[] properties);

        /// <summary>设置用户属性（区服、等级等）。</summary>
        void SetUserProperty(string key, object value);

        /// <summary>设置用户标识（登录后调用）。</summary>
        void SetUserId(string userId);

        /// <summary>立即刷出缓冲区（重要事件后调用）。</summary>
        void Flush();
    }

    [Service("analytics")]
    public sealed class LogAnalyticsService : IAnalyticsService
    {
        private readonly Dictionary<string, object> _userProperties =
            new Dictionary<string, object>(StringComparer.Ordinal);

        private string _userId;

        public void Track(string eventName, params (string Key, object Value)[] properties)
        {
            if (string.IsNullOrEmpty(eventName)) return;

            var fields = new List<LogField> { new LogField("event", eventName) };

            if (properties != null)
                foreach (var (k, v) in properties)
                    if (!string.IsNullOrEmpty(k)) fields.Add(new LogField(k, v));

            // 埋点走 Info 级别单独渠道，便于在真机日志里过滤
            NovaLog.Info(LogChannel.Business, "analytics.track", fields.ToArray());
        }

        public void SetUserProperty(string key, object value)
        {
            if (string.IsNullOrEmpty(key)) return;

            _userProperties[key] = value;
        }

        public void SetUserId(string userId)
        {
            _userId = userId;

            NovaLog.Info(LogChannel.Business, "analytics.user",
                new[] { new LogField("userId", userId ?? "-") });
        }

        public void Flush()
        {
            NovaLog.Info(LogChannel.Business, "analytics.flush",
                new[]
                {
                    new LogField("userId", _userId ?? "-"),
                    new LogField("props", _userProperties.Count),
                });
        }
    }
}
