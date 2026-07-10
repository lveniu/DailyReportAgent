namespace DailyReportAgent.Core.Llm;

/// <summary>LLM HTTP 抽象——测试打桩点。输入 prompt，返回模型原始文本。</summary>
public interface ILlmClient
{
    Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken ct = default);
}
