namespace CaorenCup.Contracts;

/// <summary>由桥接练习运行时发布；清理完成前保持练习状态。</summary>
public static class CaorenCupPracticeState
{
    private static readonly object Gate = new();
    private static bool _isPracticeActive;

    public static bool IsPracticeActive
    {
        get { lock (Gate) return _isPracticeActive; }
    }

    public static void EnterPractice()
    {
        lock (Gate) _isPracticeActive = true;
    }

    public static void EnterSleep()
    {
        lock (Gate) _isPracticeActive = false;
    }
}
