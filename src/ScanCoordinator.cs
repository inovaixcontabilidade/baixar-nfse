using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using PortalNfseLocal;

namespace NfsePainel;

public sealed record ScanRequest(string Cnpj, string StartDate, string EndDate, string OutputDirectory, string Environment,
    string CertificateFileName, string CertificateBase64, string CertificatePassword);

public sealed record ScanSnapshot(Guid Id, string State, string Message, string? Authorization, long LastNsu,
    int ProcessedDocuments, int SavedDocuments, IReadOnlyList<SavedNfse> Results);

public sealed class ScanCoordinator
{
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<Guid, ScanJob> _jobs = new();
    private Guid? _activeJob;

    public ScanSnapshot Start(ScanRequest request)
    {
        var normalizedCnpj = NfseRules.NormalizeCnpj(request.Cnpj);
        if (!DateOnly.TryParseExact(request.StartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !DateOnly.TryParseExact(request.EndDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
            throw new ArgumentException("Informe as datas no formato AAAA-MM-DD.");
        var range = new DateRange(start, end);
        if (request.CertificateFileName is not string certName || !certName.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase) && !certName.EndsWith(".p12", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Selecione um certificado A1 .pfx ou .p12.");
        if (request.CertificateBase64.Length > 4_000_000) throw new ArgumentException("O arquivo A1 excede o limite local de 3 MB.");
        if (string.IsNullOrEmpty(request.CertificatePassword)) throw new ArgumentException("Informe a senha do certificado A1.");
        var env = ParseEnvironment(request.Environment);
        var store = new DownloadStore(request.OutputDirectory);
        var id = Guid.NewGuid();
        var job = new ScanJob(id, normalizedCnpj, range, env, store);
        var pfx = Convert.FromBase64String(request.CertificateBase64);
        if (pfx.Length == 0) throw new ArgumentException("O certificado selecionado está vazio.");

        lock (_gate)
        {
            if (_activeJob is not null)
            {
                CryptographicOperations.ZeroMemory(pfx);
                throw new InvalidOperationException("Já existe uma consulta em andamento. Aguarde ou cancele a consulta atual.");
            }
            foreach (var previous in _jobs.ToArray()) _jobs.TryRemove(previous.Key, out _);
            _jobs[id] = job;
            _activeJob = id;
        }

        _ = RunAsync(job, pfx, request.CertificatePassword);
        return job.Snapshot();
    }

    public ScanSnapshot? Get(Guid id) => _jobs.TryGetValue(id, out var job) ? job.Snapshot() : null;

    public bool Cancel(Guid id)
    {
        if (!_jobs.TryGetValue(id, out var job) || job.Snapshot().State != "running") return false;
        job.Cancel();
        return true;
    }

    public IReadOnlyList<SavedNfse> List(string cnpj, string startDate, string endDate, string outputDirectory, string environment)
    {
        if (!DateOnly.TryParseExact(startDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !DateOnly.TryParseExact(endDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
            throw new ArgumentException("Informe as datas no formato AAAA-MM-DD.");
        var store = new DownloadStore(outputDirectory);
        var env = ParseEnvironment(environment);
        var range = new DateRange(start, end);
        store.ExportCached(cnpj, env, range);
        return store.List(cnpj, env, range);
    }

    private static AdnEnvironment ParseEnvironment(string environment) => environment.Equals("restricted", StringComparison.OrdinalIgnoreCase)
        ? AdnEnvironment.Restricted
        : environment.Equals("production", StringComparison.OrdinalIgnoreCase)
            ? AdnEnvironment.Production
            : throw new ArgumentException("Selecione Produção ou Produção Restrita.");

    private async Task RunAsync(ScanJob job, byte[] pfx, string password)
    {
        var diagnostic = new LocalDiagnosticLog(job.Store.Root, job.Id, job.Environment);
        diagnostic.Write("scan.started");
        try
        {
            job.SetStatus("running", "Conectando ao Portal Nacional...");
            var cursorStore = new NsuCursorStore(job.Store.Root);
            var cursor = cursorStore.Read(job.Cnpj, job.Environment);
            job.SetCursor(cursor);
            diagnostic.Write("cursor.loaded", nsu: cursor);
            using var client = new AdnClient(pfx, password, job.Cnpj, job.Environment);
            diagnostic.Write("client.ready", certificateCount: client.CertificateCount,
                clientAuthenticationUsage: client.HasClientAuthentication, keySource: client.PrivateKeySource,
                privateKeyUsable: client.PrivateKeyUsable);
            var maximumPages = 10000;

            for (var pageNumber = 0; pageNumber < maximumPages; pageNumber++)
            {
                job.Token.ThrowIfCancellationRequested();
                var requestTimer = Stopwatch.StartNew();
                diagnostic.Write("distribution.request.started", nsu: cursor);
                var page = await client.GetPageAsync(cursor, job.Token);
                requestTimer.Stop();
                diagnostic.Write("distribution.response.received", nsu: page.LastNsu, httpStatus: 200,
                    category: requestTimer.Elapsed.TotalSeconds >= 30 ? "slow-response" : "response",
                    documentCount: page.Documents.Count);
                if (string.IsNullOrEmpty(job.Authorization) && !string.IsNullOrEmpty(page.QueryType))
                    job.SetAuthorization(AdnClient.GetExpectedQueryType(page));

                if (page.Documents.Count == 0)
                {
                    job.SetStatus("completed", "Consulta concluída. A lista abaixo mostra as notas emitidas no período selecionado.");
                    break;
                }

                var nextNsu = Math.Max(page.LastNsu, page.Documents.Max(document => document.Nsu));
                if (nextNsu <= cursor) throw new InvalidDataException("A consulta não avançou o NSU; cursor preservado para a próxima tentativa.");

                foreach (var document in page.Documents)
                {
                    job.Token.ThrowIfCancellationRequested();
                    var cached = job.Store.CacheIssued(document.Xml, job.Cnpj, job.Environment);
                    job.IncrementProcessed(cached?.IsNew == true);
                }

                cursorStore.Write(job.Cnpj, job.Environment, nextNsu);
                cursor = nextNsu;
                job.SetCursor(cursor);
                diagnostic.Write("cursor.saved", nsu: cursor, documentCount: page.Documents.Count);
                job.RefreshResults();

                if (page.MaxNsu > 0 && cursor >= page.MaxNsu)
                {
                    job.SetStatus("completed", "Consulta concluída. A lista abaixo mostra as notas emitidas no período selecionado.");
                    break;
                }

                if (pageNumber == maximumPages - 1)
                    job.SetStatus("paused", "Limite de segurança de lotes atingido. Clique em continuar para retomar do NSU salvo.");
            }
        }
        catch (OperationCanceledException) when (!job.Token.IsCancellationRequested)
        {
            diagnostic.Write("scan.failed", nsu: job.Snapshot().LastNsu, errorType: "TimeoutException", category: "timeout");
            job.SetStatus("failed", "O Portal Nacional não respondeu em até 60 segundos. Aguarde e tente novamente; o cursor NSU foi preservado.");
        }
        catch (OperationCanceledException)
        {
            diagnostic.Write("scan.cancelled", nsu: job.Snapshot().LastNsu, category: "cancelled");
            job.SetStatus("cancelled", "Consulta cancelada. Arquivos já salvos foram preservados; uma nova execução continuará do NSU seguro.");
        }
        catch (HttpRequestException exception)
        {
            diagnostic.Write("scan.failed", nsu: job.Snapshot().LastNsu, httpStatus: exception.StatusCode is null ? null : (int)exception.StatusCode,
                errorType: nameof(HttpRequestException), category: AdnClient.GetTransportCategory(exception),
                transportDetail: AdnClient.GetSafeTransportDetail(exception));
            job.SetStatus("failed", AdnClient.DescribeTransportFailure(exception));
        }
        catch (Exception exception)
        {
            var apiException = exception as AdnApiException;
            var category = exception switch
            {
                AdnApiException { Code: "E2210" or "E2211" or "E2212" or "E2213" or "E2214" } => "certificate",
                AdnApiException { Code: "E2245" } => "authorization",
                AdnApiException when exception.Message.Contains("A1", StringComparison.OrdinalIgnoreCase) => "certificate",
                AdnApiException => "api",
                InvalidDataException => "response-data",
                IOException or UnauthorizedAccessException => "local-file",
                ArgumentException => "input-or-certificate",
                _ => "unexpected",
            };
            diagnostic.Write("scan.failed", nsu: job.Snapshot().LastNsu, httpStatus: apiException?.HttpStatus,
                apiCode: apiException?.Code, errorType: exception.GetType().Name, category: category);
            var message = exception is AdnApiException or ArgumentException or InvalidDataException or IOException
                ? exception.Message
                : "A consulta falhou. Confira o certificado, a autorização e a conexão e tente novamente.";
            job.SetStatus("failed", message);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
            job.Finish();
            diagnostic.Write("scan.ended", nsu: job.Snapshot().LastNsu, category: job.Snapshot().State);
            lock (_gate)
            {
                if (_activeJob == job.Id) _activeJob = null;
            }
        }
    }

    private sealed class ScanJob(Guid id, string cnpj, DateRange range, AdnEnvironment environment, DownloadStore store)
    {
        private readonly object _sync = new();
        private readonly CancellationTokenSource _cancellation = new();
        private string _state = "starting";
        private string _message = "Preparando consulta...";
        private string? _authorization;
        private long _lastNsu;
        private int _processed;
        private int _saved;
        private bool _finished;
        private IReadOnlyList<SavedNfse> _results = Array.Empty<SavedNfse>();

        public Guid Id { get; } = id;
        public string Cnpj { get; } = cnpj;
        public AdnEnvironment Environment { get; } = environment;
        public DownloadStore Store { get; } = store;
        public CancellationToken Token => _cancellation.Token;
        public string? Authorization { get { lock (_sync) return _authorization; } }

        public void SetStatus(string state, string message)
        {
            lock (_sync) { _state = state; _message = message; }
        }
        public void SetCursor(long value) { lock (_sync) _lastNsu = value; }
        public void SetAuthorization(string value) { lock (_sync) _authorization = value; }
        public void IncrementProcessed(bool saved) { lock (_sync) { _processed++; if (saved) _saved++; } }
        public void RefreshResults()
        {
            Store.ExportCached(Cnpj, Environment, range);
            lock (_sync) _results = Store.List(Cnpj, Environment, range);
        }
        public void Cancel() { lock (_sync) { if (!_finished) _cancellation.Cancel(); } }
        public void Finish()
        {
            try { RefreshResults(); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                SetStatus("failed", "Os XMLs recebidos continuam no cache local, mas não foi possível exportar o intervalo para a pasta escolhida.");
            }
            finally
            {
                lock (_sync) { _finished = true; _cancellation.Dispose(); }
            }
        }
        public ScanSnapshot Snapshot()
        {
            lock (_sync) return new ScanSnapshot(Id, _state, _message, _authorization, _lastNsu, _processed, _saved, _results.ToArray());
        }
    }
}
