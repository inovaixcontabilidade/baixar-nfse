using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NfsePainel;

/// <summary>
/// Writes a privacy-minimized local trace. It intentionally accepts only operational fields;
/// certificate data, company identifiers, request/response bodies and exception text are never logged.
/// </summary>
public sealed class LocalDiagnosticLog
{
    private static readonly object WriteLock = new();
    private static readonly Regex SafeCode = new("^E[0-9]{4}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly string _filePath;
    private readonly Guid _jobId;
    private readonly string _environment;

    public LocalDiagnosticLog(string outputRoot, Guid jobId, AdnEnvironment environment)
    {
        _filePath = Path.Combine(GetLogDirectory(outputRoot), $"scan-{DateTime.Now:yyyy-MM-dd}.jsonl");
        _jobId = jobId;
        _environment = environment == AdnEnvironment.Production ? "production" : "restricted";
    }

    public static string GetLogDirectory(string outputRoot) =>
        Path.Combine(Path.GetFullPath(Environment.ExpandEnvironmentVariables(outputRoot.Trim())), ".controle-adn", "logs");

    public void Write(string eventName, long? nsu = null, int? httpStatus = null, string? apiCode = null,
        string? errorType = null, string? category = null, int? documentCount = null,
        int? certificateCount = null, bool? clientAuthenticationUsage = null, string? keySource = null,
        bool? privateKeyUsable = null, string? transportDetail = null)
    {
        var entry = new
        {
            at = DateTimeOffset.UtcNow,
            job = _jobId.ToString("N"),
            environment = _environment,
            eventName,
            nsu,
            httpStatus,
            apiCode = apiCode is not null && SafeCode.IsMatch(apiCode) ? apiCode : null,
            errorType,
            category,
            documentCount,
            certificateCount,
            clientAuthenticationUsage,
            keySource,
            privateKeyUsable,
            transportDetail,
        };

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var line = JsonSerializer.Serialize(entry) + Environment.NewLine;
            lock (WriteLock) File.AppendAllText(_filePath, line, new UTF8Encoding(false));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
