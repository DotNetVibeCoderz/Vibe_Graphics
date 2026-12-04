namespace Blitz.Net.Animation;

/// <summary>Standard easing curves (Robert Penner's set). All map 0..1 to 0..1 (some overshoot).</summary>
public enum Ease : byte
{
    Linear,
    InQuad, OutQuad, InOutQuad,
    InCubic, OutCubic, InOutCubic,
    InQuart, OutQuart, InOutQuart,
    InSine, OutSine, InOutSine,
    InExpo, OutExpo, InOutExpo,
    InCirc, OutCirc, InOutCirc,
    InBack, OutBack, InOutBack,
    InElastic, OutElastic, InOutElastic,
    InBounce, OutBounce, InOutBounce,
    /// <summary>Holds the start value until the end (step).</summary>
    Step,
}

public static class Easing
{
    public static float Evaluate(Ease ease, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        const float c1 = 1.70158f, c2 = c1 * 1.525f, c3 = c1 + 1f, c4 = 2f * MathF.PI / 3f, c5 = 2f * MathF.PI / 4.5f;
        return ease switch
        {
            Ease.Linear => t,
            Ease.InQuad => t * t,
            Ease.OutQuad => 1 - (1 - t) * (1 - t),
            Ease.InOutQuad => t < 0.5f ? 2 * t * t : 1 - MathF.Pow(-2 * t + 2, 2) / 2,
            Ease.InCubic => t * t * t,
            Ease.OutCubic => 1 - MathF.Pow(1 - t, 3),
            Ease.InOutCubic => t < 0.5f ? 4 * t * t * t : 1 - MathF.Pow(-2 * t + 2, 3) / 2,
            Ease.InQuart => t * t * t * t,
            Ease.OutQuart => 1 - MathF.Pow(1 - t, 4),
            Ease.InOutQuart => t < 0.5f ? 8 * t * t * t * t : 1 - MathF.Pow(-2 * t + 2, 4) / 2,
            Ease.InSine => 1 - MathF.Cos(t * MathF.PI / 2),
            Ease.OutSine => MathF.Sin(t * MathF.PI / 2),
            Ease.InOutSine => -(MathF.Cos(MathF.PI * t) - 1) / 2,
            Ease.InExpo => t == 0 ? 0 : MathF.Pow(2, 10 * t - 10),
            Ease.OutExpo => t == 1 ? 1 : 1 - MathF.Pow(2, -10 * t),
            Ease.InOutExpo => t == 0 ? 0 : t == 1 ? 1 : t < 0.5f ? MathF.Pow(2, 20 * t - 10) / 2 : (2 - MathF.Pow(2, -20 * t + 10)) / 2,
            Ease.InCirc => 1 - MathF.Sqrt(1 - t * t),
            Ease.OutCirc => MathF.Sqrt(1 - (t - 1) * (t - 1)),
            Ease.InOutCirc => t < 0.5f ? (1 - MathF.Sqrt(1 - 4 * t * t)) / 2 : (MathF.Sqrt(1 - MathF.Pow(-2 * t + 2, 2)) + 1) / 2,
            Ease.InBack => c3 * t * t * t - c1 * t * t,
            Ease.OutBack => 1 + c3 * MathF.Pow(t - 1, 3) + c1 * MathF.Pow(t - 1, 2),
            Ease.InOutBack => t < 0.5f ? MathF.Pow(2 * t, 2) * ((c2 + 1) * 2 * t - c2) / 2 : (MathF.Pow(2 * t - 2, 2) * ((c2 + 1) * (t * 2 - 2) + c2) + 2) / 2,
            Ease.InElastic => t == 0 ? 0 : t == 1 ? 1 : -MathF.Pow(2, 10 * t - 10) * MathF.Sin((t * 10 - 10.75f) * c4),
            Ease.OutElastic => t == 0 ? 0 : t == 1 ? 1 : MathF.Pow(2, -10 * t) * MathF.Sin((t * 10 - 0.75f) * c4) + 1,
            Ease.InOutElastic => t == 0 ? 0 : t == 1 ? 1 : t < 0.5f
                ? -(MathF.Pow(2, 20 * t - 10) * MathF.Sin((20 * t - 11.125f) * c5)) / 2
                : MathF.Pow(2, -20 * t + 10) * MathF.Sin((20 * t - 11.125f) * c5) / 2 + 1,
            Ease.InBounce => 1 - OutBounce(1 - t),
            Ease.OutBounce => OutBounce(t),
            Ease.InOutBounce => t < 0.5f ? (1 - OutBounce(1 - 2 * t)) / 2 : (1 + OutBounce(2 * t - 1)) / 2,
            Ease.Step => t >= 1 ? 1 : 0,
            _ => t,
        };
    }

    private static float OutBounce(float t)
    {
        const float n1 = 7.5625f, d1 = 2.75f;
        if (t < 1 / d1) return n1 * t * t;
        if (t < 2 / d1) { t -= 1.5f / d1; return n1 * t * t + 0.75f; }
        if (t < 2.5 / d1) { t -= 2.25f / d1; return n1 * t * t + 0.9375f; }
        t -= 2.625f / d1; return n1 * t * t + 0.984375f;
    }
}
