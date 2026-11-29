namespace Cantus.Client.Services;

public interface ILocalServerStateStore
{
    /// <summary>The control token of the server this app last started, or null when it started none.</summary>
    string? ReadControlToken();

    void SaveControlToken(string controlToken);

    void Clear();
}
