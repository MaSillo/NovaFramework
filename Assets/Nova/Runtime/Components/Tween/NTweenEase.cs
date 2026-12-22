using Nova.Components.Lean;

namespace Nova.Components
{
    /// <summary>Serialized easing identifiers. Keep values 1 through 31 stable across releases.</summary>
    public enum NTweenEase
    {
        Linear = 1,
        OutQuad = 2,
        InQuad = 3,
        InOutQuad = 4,
        InCubic = 5,
        OutCubic = 6,
        InOutCubic = 7,
        InQuart = 8,
        OutQuart = 9,
        InOutQuart = 10,
        InQuint = 11,
        OutQuint = 12,
        InOutQuint = 13,
        InSine = 14,
        OutSine = 15,
        InOutSine = 16,
        InExpo = 17,
        OutExpo = 18,
        InOutExpo = 19,
        InCirc = 20,
        OutCirc = 21,
        InOutCirc = 22,
        InBounce = 23,
        OutBounce = 24,
        InOutBounce = 25,
        InBack = 26,
        OutBack = 27,
        InOutBack = 28,
        InElastic = 29,
        OutElastic = 30,
        InOutElastic = 31,
    }

    public sealed partial class nTween
    {
        /// <summary>Sample the LeanTween curve. Back and Elastic may overshoot between exact endpoints.</summary>
        public static float Evaluate(NTweenEase ease, float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            switch (ease)
            {
                case NTweenEase.OutQuad: return LeanTween.easeOutQuad(0f, 1f, t);
                case NTweenEase.InQuad: return LeanTween.easeInQuad(0f, 1f, t);
                case NTweenEase.InOutQuad: return LeanTween.easeInOutQuad(0f, 1f, t);
                case NTweenEase.InCubic: return LeanTween.easeInCubic(0f, 1f, t);
                case NTweenEase.OutCubic: return LeanTween.easeOutCubic(0f, 1f, t);
                case NTweenEase.InOutCubic: return LeanTween.easeInOutCubic(0f, 1f, t);
                case NTweenEase.InQuart: return LeanTween.easeInQuart(0f, 1f, t);
                case NTweenEase.OutQuart: return LeanTween.easeOutQuart(0f, 1f, t);
                case NTweenEase.InOutQuart: return LeanTween.easeInOutQuart(0f, 1f, t);
                case NTweenEase.InQuint: return LeanTween.easeInQuint(0f, 1f, t);
                case NTweenEase.OutQuint: return LeanTween.easeOutQuint(0f, 1f, t);
                case NTweenEase.InOutQuint: return LeanTween.easeInOutQuint(0f, 1f, t);
                case NTweenEase.InSine: return LeanTween.easeInSine(0f, 1f, t);
                case NTweenEase.OutSine: return LeanTween.easeOutSine(0f, 1f, t);
                case NTweenEase.InOutSine: return LeanTween.easeInOutSine(0f, 1f, t);
                case NTweenEase.InExpo: return LeanTween.easeInExpo(0f, 1f, t);
                case NTweenEase.OutExpo: return LeanTween.easeOutExpo(0f, 1f, t);
                case NTweenEase.InOutExpo: return LeanTween.easeInOutExpo(0f, 1f, t);
                case NTweenEase.InCirc: return LeanTween.easeInCirc(0f, 1f, t);
                case NTweenEase.OutCirc: return LeanTween.easeOutCirc(0f, 1f, t);
                case NTweenEase.InOutCirc: return LeanTween.easeInOutCirc(0f, 1f, t);
                case NTweenEase.InBounce: return LeanTween.easeInBounce(0f, 1f, t);
                case NTweenEase.OutBounce: return LeanTween.easeOutBounce(0f, 1f, t);
                case NTweenEase.InOutBounce: return LeanTween.easeInOutBounce(0f, 1f, t);
                case NTweenEase.InBack: return LeanTween.easeInBack(0f, 1f, t);
                case NTweenEase.OutBack: return LeanTween.easeOutBack(0f, 1f, t);
                case NTweenEase.InOutBack: return LeanTween.easeInOutBack(0f, 1f, t);
                case NTweenEase.InElastic: return LeanTween.easeInElastic(0f, 1f, t);
                case NTweenEase.OutElastic: return LeanTween.easeOutElastic(0f, 1f, t);
                case NTweenEase.InOutElastic: return LeanTween.easeInOutElastic(0f, 1f, t);
                default: return t;
            }
        }
    }
}
