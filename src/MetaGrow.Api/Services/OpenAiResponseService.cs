using System.ClientModel;
using System.ClientModel.Primitives;
using MetaGrow.Api.Models;
using OpenAI.Responses;

namespace MetaGrow.Api.Services;

// Responses remains an experimental SDK surface; contain that dependency in this one adapter.
#pragma warning disable OPENAI001

/// <summary>Server-only, bounded model calls. Never logs credentials, prompts, report data or raw provider errors.</summary>
public interface IOpenAiResponseService
{
    Task<OpenAiTextResult> GenerateAsync(string instructions, string input, string? schema, int maxOutputTokens,
        CancellationToken cancellationToken, string schemaName = "soil_key_actions");
}

// Soil, banana and multi-crop requests share credentials, timeouts and the no-storage policy.
public sealed class OpenAiResponseService : IOpenAiResponseService
{
    private readonly ResponsesClient? _client;
    private readonly ILogger<OpenAiResponseService> _logger;
    public string Model { get; }
    public bool IsConfigured => _client is not null;

    public OpenAiResponseService(IConfiguration configuration, ILogger<OpenAiResponseService> logger)
    {
        _logger = logger;
        Model = configuration["MetaGrow:OpenAIModel"]?.Trim() is { Length: > 0 } model ? model : "gpt-6.1-terra";
        // ASP.NET converts MetaGrow__OpenAIKey to this key. It is plaintext, not a Metagen encrypted setting.
        var apiKey = configuration["MetaGrow:OpenAIKey"];
        if (!string.IsNullOrWhiteSpace(apiKey))
            _client = new(new ApiKeyCredential(apiKey.Trim()), new ResponsesClientOptions
            {
                NetworkTimeout = TimeSpan.FromSeconds(60), RetryPolicy = new ClientRetryPolicy(1),
                EnableDistributedTracing = false
            });
    }

    public async Task<OpenAiTextResult> GenerateAsync(string instructions, string input, string? schema,
        int maxOutputTokens, CancellationToken cancellationToken, string schemaName = "soil_key_actions")
    {
        if (_client is null)
            throw new InvalidOperationException("OpenAI is not configured for this API process. Set MetaGrow__OpenAIKey and restart the API and its hosting process.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var options = new CreateResponseOptions
        {
            Model = Model, Instructions = instructions, StoredOutputEnabled = false,
            MaxOutputTokenCount = maxOutputTokens
        };
        options.InputItems.Add(ResponseItem.CreateUserMessageItem(input));
        if (schema is not null)
            options.TextOptions = new() { TextFormat = ResponseTextFormat.CreateJsonSchemaFormat(schemaName, BinaryData.FromString(schema), jsonSchemaIsStrict: true) };
        try
        {
            var response = (await _client.CreateResponseAsync(options, timeout.Token)).Value;
            var text = response.GetOutputText();
            // Refusals, incomplete output and reasoning-only responses must never become report advice.
            if (response.Status != ResponseStatus.Completed || string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException("OpenAI did not return a complete answer. Try again; existing report actions have been preserved.");
            var result = new OpenAiTextResult(text, response.Model, response.Usage?.InputTokenCount ?? 0, response.Usage?.OutputTokenCount ?? 0);
            _logger.LogInformation("OpenAI request completed using {Model}; input tokens {InputTokens}, output tokens {OutputTokens}", result.Model, result.InputTokens, result.OutputTokens);
            return result;
        }
        catch (ClientResultException error)
        {
            _logger.LogWarning("OpenAI request failed with HTTP status {Status}", error.Status);
            throw new InvalidOperationException(error.Status switch
            {
                401 or 403 => "OpenAI rejected the API credential or its permissions. Check the key, its expiry and Responses API access.",
                429 => "OpenAI's usage or rate limit was reached. Check the project limits and billing, then retry later.",
                400 or 404 => "OpenAI could not use the configured model or request. Check MetaGrow__OpenAIModel and the project's model access.",
                _ => "OpenAI is temporarily unavailable. Try again; existing report actions have been preserved."
            });
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("The OpenAI request timed out. Try again; existing report actions have been preserved.");
        }
        catch (HttpRequestException)
        {
            throw new InvalidOperationException("The API server could not reach OpenAI. Check its internet connection and retry.");
        }
    }
}

