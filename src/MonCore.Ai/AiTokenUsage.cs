namespace MonCore.Ai;

public readonly record struct AiTokenUsage(long Input, long Output, int Requests, int ReportedRequests)
{
    public static AiTokenUsage Unavailable => new(0, 0, 1, 0);
    public long Total => Input + Output;
    public bool IsPartial => ReportedRequests < Requests;

    public static AiTokenUsage operator +(AiTokenUsage left, AiTokenUsage right) =>
        new(left.Input + right.Input, left.Output + right.Output, left.Requests + right.Requests,
            left.ReportedRequests + right.ReportedRequests);
}
