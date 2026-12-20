namespace WinMon.Ai;

internal readonly record struct AiTokenUsage(long Input, long Output, int Requests, int ReportedRequests)
{
    internal static AiTokenUsage Unavailable => new(0, 0, 1, 0);
    internal long Total => Input + Output;
    internal bool IsPartial => ReportedRequests < Requests;

    public static AiTokenUsage operator +(AiTokenUsage left, AiTokenUsage right) =>
        new(left.Input + right.Input, left.Output + right.Output, left.Requests + right.Requests,
            left.ReportedRequests + right.ReportedRequests);
}
