using EsCode.Api.Contracts;
using EsCode.Api.Infrastructure;
using EsCode.Application.Interfaces;
using EsCode.Application.Models;
using EsCode.Application.Services.Models;
using EsCode.Domain.Entities;
using EsCode.Domain.Enums;
using EsCode.Domain.Models;
using Microsoft.AspNetCore.Mvc;

namespace EsCode.Api.Controllers;

[ApiController]
[Route("api")]
public sealed class ProvidersController : ControllerBase
{
    private readonly ISettingsService _settingsService;
    private readonly ISecretProtector _secretProtector;
    private readonly ILlmClientFactory _llmClientFactory;

    public ProvidersController(
        ISettingsService settingsService,
        ISecretProtector secretProtector,
        ILlmClientFactory llmClientFactory)
    {
        _settingsService = settingsService;
        _secretProtector = secretProtector;
        _llmClientFactory = llmClientFactory;
    }

    [HttpGet("models/providers")]
    public async Task<ActionResult<List<ProviderViewDto>>> GetProviders(CancellationToken ct)
    {
        var list = await _settingsService.GetProvidersAsync(ct);
        var dtos = new List<ProviderViewDto>(list.Count);
        foreach (var p in list)
        {
            var plain = string.IsNullOrWhiteSpace(p.EncryptedApiKey) ? string.Empty : _secretProtector.Unprotect(p.EncryptedApiKey);
            dtos.Add(ToProviderDto(p, plain));
        }
        return Ok(dtos);
    }

    [HttpPost("models/providers")]
    public async Task<ActionResult<ProviderViewDto>> SaveProvider([FromBody] SaveProviderDto dto, CancellationToken ct)
    {
        var saved = await _settingsService.SaveProviderAsync(dto.Provider, dto.RawApiKey, ct);
        var plain = await _settingsService.GetDecryptedApiKeyAsync(saved.Id, ct);
        return Ok(ToProviderDto(saved, plain));
    }

    [HttpDelete("models/providers/{id}")]
    public async Task<IActionResult> DeleteProvider(string id, CancellationToken ct)
    {
        await _settingsService.DeleteProviderAsync(id, ct);
        return NoContent();
    }

    [HttpPost("models/providers/{id}/discover")]
    public async Task<ActionResult<ProviderViewDto>> DiscoverModels(string id, CancellationToken ct)
    {
        var provider = await _settingsService.GetProviderAsync(id, ct);
        if (provider is null) return NotFound(new { error = "Provider not found." });

        var apiKey = await _settingsService.GetDecryptedApiKeyAsync(id, ct);
        var client = _llmClientFactory.CreateClient(provider.Kind);
        try
        {
            var models = await client.DiscoverModelsAsync(provider, apiKey, ct);
            if (models.Count > 0)
            {
                provider.Models = DiscoveredModelMerger.Merge(provider.Models, models);
                if (string.IsNullOrWhiteSpace(provider.DefaultModel) ||
                    models.All(m => !string.Equals(m.Id, provider.DefaultModel, StringComparison.OrdinalIgnoreCase)))
                {
                    var preferred = provider.Kind == Domain.Enums.LlmProviderKind.LcwGpt
                        ? models.FirstOrDefault(m => string.Equals(m.Id, "gemini-2.5-pro", StringComparison.OrdinalIgnoreCase))
                        : null;
                    provider.DefaultModel = preferred?.Id ?? models[0].Id;
                }
                await _settingsService.SaveProviderAsync(provider, null, ct);
            }
            return Ok(ToProviderDto(provider, apiKey));
        }
        catch (Exception ex)
        {
            return BadRequest(new { error = $"Model discovery failed: {ex.Message}" });
        }
    }

    [HttpPost("models/providers/{id}/test")]
    public async Task<IActionResult> TestProvider(string id, [FromQuery] string? modelId, CancellationToken ct)
    {
        var provider = await _settingsService.GetProviderAsync(id, ct);
        if (provider is null) return NotFound(new { error = "Provider not found." });

        var apiKey = await _settingsService.GetDecryptedApiKeyAsync(id, ct);
        var client = _llmClientFactory.CreateClient(provider.Kind);
        var (success, message, latencyMs) = await client.TestConnectionAsync(provider, apiKey, modelId, ct);
        return Ok(new { success, message, latencyMs });
    }

    private ProviderViewDto ToProviderDto(LlmProviderConfig p, string plainKey) =>
        new(
            p.Id,
            p.Name,
            (int)p.Kind,
            p.BaseUrl,
            !string.IsNullOrWhiteSpace(plainKey),
            _secretProtector.Mask(plainKey),
            p.IsLocal,
            p.IsEnabled,
            p.DefaultModel,
            p.Models,
            p.FallbackModel,
            p.IsFreeTier);
}
