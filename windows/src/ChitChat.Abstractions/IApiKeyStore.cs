namespace ChitChat.Abstractions;

/// <summary>Cloud service used for optional AI enhancement. The values are saved in settings.</summary>
public enum AiProvider
{
    /// <summary>OpenAI's Responses API.</summary>
    OpenAi = 0,
    /// <summary>Anthropic's Messages API.</summary>
    Claude = 1,
}

/// <summary>Access to one provider's API key for the current desktop account.</summary>
public interface IApiKeyStore
{
    /// <summary>Reads the saved key, or returns null if none exists.</summary>
    string? Read();

    /// <summary>Saves or replaces the key.</summary>
    /// <param name="key">The API credential.</param>
    void Save(string key);

    /// <summary>Removes the saved key if present.</summary>
    void Remove();
}
