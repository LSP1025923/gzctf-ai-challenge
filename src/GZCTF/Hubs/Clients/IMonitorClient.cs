namespace GZCTF.Hubs.Clients;

public interface IMonitorClient
{
    /// <summary>
    /// 接收到比赛事件信息
    /// </summary>
    public Task ReceivedGameEvent(GameEvent gameEvent);

    /// <summary>
    /// 接收到比赛提交信息
    /// </summary>
    public Task ReceivedSubmissions(Submission submission);

    /// <summary>
    /// Receive a new or updated AI-assisted solving risk signal.
    /// </summary>
    public Task ReceivedAiRiskEvent(Models.Request.Game.AiRiskEventModel riskEvent);
}
