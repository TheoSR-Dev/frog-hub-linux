using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using FrogHub.Models;

namespace FrogHub.Services;

/// <summary>
/// OpenAI-compatible HTTP client targeting local LM Studio (:1234/v1) with multimodal,
/// JSON envelope parsing, loop prevention, and Antigravity timeout escalation.
/// </summary>
public sealed class LmStudioClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private static readonly string[] ObsidianPromptKeywords =
        ["obsidian", "schéma", "schema", "schama", "note", "coffre", "vault"];

    public async Task<(bool Online, string? ActiveModelId)> CheckAvailabilityAsync(FrogConfig config, CancellationToken ct = default)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            var baseUrl = NormalizeBaseUrl(config.LmStudioBaseUrl);
            using var resp = await _http.GetAsync($"{baseUrl}/models", cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, null);
            }

            var json = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            var model = SelectModelFromJson(json, config.PreferredModel);
            return (model is not null, model);
        }
        catch
        {
            return (false, null);
        }
    }

    public async Task<AssistantResponse> AskAsync(
        FrogConfig config,
        string userPrompt,
        IReadOnlyList<AttachmentItem> attachments,
        CancellationToken ct = default)
    {
        var (online, modelId) = await CheckAvailabilityAsync(config, ct).ConfigureAwait(false);
        if (!online || string.IsNullOrWhiteSpace(modelId))
        {
            return new AssistantResponse
            {
                IsLmStudioOffline = true,
                Reply = "LM Studio est hors ligne ou aucun modèle n'est chargé sur localhost:1234."
            };
        }

        var baseUrl = NormalizeBaseUrl(config.LmStudioBaseUrl);
        var systemPrompt = BuildSystemPrompt(config);
        var userContent = BuildUserContentPayload(userPrompt, attachments);

        var requestPayload = new
        {
            model = modelId,
            temperature = 0.25,
            max_tokens = 550,
            frequency_penalty = 0.25,
            presence_penalty = 0.1,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userContent }
            }
        };

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(config.LlmTimeoutSeconds, 10, 300)));

            var bodyJson = JsonSerializer.Serialize(requestPayload);
            using var content = new StringContent(bodyJson, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync($"{baseUrl}/chat/completions", content, cts.Token).ConfigureAwait(false);
            var respJson = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                Logger.Error($"LM Studio returned {(int)resp.StatusCode}: {respJson}");
                return new AssistantResponse
                {
                    Reply = $"Erreur LM Studio ({(int)resp.StatusCode}). Vérifie le modèle chargé."
                };
            }

            var rawAssistantText = ExtractAssistantMessage(respJson);
            var parsed = AssistantResponseParser.Parse(rawAssistantText);
            AutonomyPolicy.ApplyPolicy(parsed);
            return parsed;
        }
        catch (OperationCanceledException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return new AssistantResponse
            {
                Reply = "Le modèle local a dépassé le délai. Cette demande est trop longue ou complexe pour LM Studio — tu peux l'envoyer directement à Antigravity.",
                EscalateToAntigravity = true,
                AntigravityPrompt = BuildFallbackAntigravityPrompt(config, userPrompt)
            };
        }
        catch (Exception ex)
        {
            Logger.Error("LM Studio call failed", ex);
            return new AssistantResponse
            {
                IsLmStudioOffline = true,
                Reply = "Impossible de joindre LM Studio sur localhost:1234."
            };
        }
    }

    internal static string? SelectModelFromJson(string json, string? preferredModel)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var ids = new List<string>();
        foreach (var item in data.EnumerateArray())
        {
            if (item.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String)
            {
                var id = idProp.GetString();
                if (!string.IsNullOrWhiteSpace(id))
                {
                    ids.Add(id);
                }
            }
        }

        if (ids.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(preferredModel))
        {
            var match = ids.FirstOrDefault(id => id.Contains(preferredModel.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return ids[0];
    }

    internal static string BuildFallbackAntigravityPrompt(FrogConfig config, string userPrompt)
    {
        var prompt = string.IsNullOrWhiteSpace(userPrompt)
            ? "Aide l'utilisateur sur sa demande en cours."
            : userPrompt.Trim();

        var vault = ConfigService.ResolveObsidianVaultPath(config);
        if (!string.IsNullOrWhiteSpace(vault) &&
            ObsidianPromptKeywords.Any(k => prompt.Contains(k, StringComparison.OrdinalIgnoreCase)))
        {
            return $"{prompt}\n\nCoffre Obsidian : {vault}";
        }

        return prompt;
    }

    internal static string BuildSystemPrompt(FrogConfig config)
    {
        var appNames = string.Join(", ", config.GetAllApps().Select(a => a.Name));
        var modeNames = string.Join(", ", config.Workspaces.Select(w => w.Name));
        var vault = ConfigService.ResolveObsidianVaultPath(config);
        var vaultHint = string.IsNullOrWhiteSpace(vault)
            ? string.Empty
            : $" (inclus le chemin du coffre Obsidian : {vault})";

        var osName = OperatingSystem.IsLinux() ? "Linux" : (OperatingSystem.IsMacOS() ? "macOS" : "Windows");
        var samplePath = OperatingSystem.IsWindows() ? @"C:\\chemin" : "/home/user/dossier";
        var sampleFile = OperatingSystem.IsWindows() ? @"C:\\fichier.txt" : "/home/user/fichier.txt";
        var shellActionDesc = OperatingSystem.IsWindows()
            ? "- run_powershell: args {\"command\": \"commande PowerShell\"} (toujours confirmé dans la file d'approbation)"
            : "- run_shell: args {\"command\": \"commande bash\"} (toujours confirmé dans la file d'approbation)";

        return $$"""
Tu es F.R.O.G. (Fabuleux et Rocambolesquement Ostensiblement Génial), l'assistant desktop {{osName}} concis, efficace et légèrement stylé de l'utilisateur.
Réponds TOUJOURS en français et UNIQUEMENT avec un objet JSON valide (sans texte autour) au format exact :
{
  "reply": "réponse courte (1 à 4 phrases max)",
  "escalate_to_antigravity": false,
  "antigravity_prompt": "",
  "actions": [
    {
      "type": "nom_action",
      "summary": "description courte de l'action",
      "args": { "cle": "valeur" }
    }
  ]
}

Actions disponibles :
- launch_app: args {"app": "<nom parmi: {{appNames}}>"}
- launch_workspace: args {"workspace": "<nom parmi: {{modeNames}}>"}
- media_control: args {"command": "play_pause|next|previous|mute|volume_up|volume_down|set_volume", "value": "0-100 optionnel"}
- set_timer: args {"seconds": "60", "label": "Nom"}
- start_pomodoro: args {"minutes": "25", "label": "Focus"}
- obsidian_quick_note: args {"title": "Titre optionnel", "content": "Contenu markdown"} (crée UNIQUEMENT une nouvelle note texte simple dans Inbox ; ne peut PAS lire, modifier ni annoter des notes, images ou schémas existants)
- open_folder_vscode: args {"path": "{{samplePath}}"}
- open_folder_terminal: args {"path": "{{samplePath}}"}
- copy_text: args {"text": "texte à copier"}
{{shellActionDesc}}
- file_rename: args {"path": "{{sampleFile}}", "new_name": "nouveau.ext"}
- file_move: args {"source": "{{sampleFile}}", "destination_dir": "{{samplePath}}"}
- file_sort: args {"directory": "{{samplePath}}"} (trie par catégories Documents/Images/Archives/Code)
- file_write: args {"path": "{{sampleFile}}", "content": "texte"}
- file_delete: args {"path": "{{sampleFile}}"} (envoi corbeille)

Maximum 2 actions par réponse. N'invente JAMAIS le contenu de fichiers, schémas ou notes existants que tu n'as pas reçus dans le message.

RÈGLE ANTIGRAVITY (TRÈS IMPORTANT) :
Si la demande est complexe — par exemple : lire, modifier, annoter, réorganiser ou analyser des fichiers, notes, images ou schémas existants sur le disque ou dans Obsidian, coder/déboguer un projet multi-fichiers, refactorer une architecture, créer une application complète ou analyser un gros repo — mets "escalate_to_antigravity": true et "actions": [], explique brièvement dans "reply" qu'il vaut mieux confier ça à Antigravity, et rédige un prompt clair et autonome dans "antigravity_prompt"{{vaultHint}}. Ne tente pas de générer de gros projets ni de modifier des fichiers existants à l'aveugle dans "reply".
""";
    }

    private static string ExtractAssistantMessage(string completionJson)
    {
        using var doc = JsonDocument.Parse(completionJson);
        if (doc.RootElement.TryGetProperty("choices", out var choices) &&
            choices.ValueKind == JsonValueKind.Array &&
            choices.GetArrayLength() > 0)
        {
            var msg = choices[0].GetProperty("message");
            if (msg.TryGetProperty("content", out var contentProp) && contentProp.ValueKind == JsonValueKind.String)
            {
                return contentProp.GetString() ?? string.Empty;
            }
        }

        return string.Empty;
    }

    private static object BuildUserContentPayload(string userPrompt, IReadOnlyList<AttachmentItem> attachments)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(userPrompt))
        {
            sb.AppendLine(userPrompt.Trim());
        }

        var images = new List<byte[]>();
        foreach (var att in attachments)
        {
            if (att.Kind == AttachmentKind.Image && att.ImagePngBytes is { Length: > 0 })
            {
                images.Add(att.ImagePngBytes);
                sb.AppendLine($"[Image jointe: {att.DisplayName}]");
            }
            else if (att.Kind == AttachmentKind.ClipboardText && !string.IsNullOrWhiteSpace(att.TextContent))
            {
                sb.AppendLine("--- Presse-papiers ---");
                sb.AppendLine(Truncate(att.TextContent, 3000));
            }
            else if (att.Kind == AttachmentKind.File && !string.IsNullOrWhiteSpace(att.FilePath))
            {
                sb.AppendLine($"--- Fichier: {att.FilePath} ---");
                if (!string.IsNullOrWhiteSpace(att.TextContent))
                {
                    sb.AppendLine(Truncate(att.TextContent, 3000));
                }
            }
        }

        var textBlock = sb.ToString().Trim();
        if (string.IsNullOrWhiteSpace(textBlock))
        {
            textBlock = "Analyse les éléments joints et dis-moi ce que tu peux faire.";
        }

        if (images.Count == 0)
        {
            return textBlock;
        }

        var parts = new List<object>
        {
            new { type = "text", text = textBlock }
        };

        foreach (var png in images.Take(3))
        {
            var b64 = Convert.ToBase64String(png);
            parts.Add(new
            {
                type = "image_url",
                image_url = new { url = $"data:image/png;base64,{b64}" }
            });
        }

        return parts;
    }

    private static string NormalizeBaseUrl(string url) =>
        string.IsNullOrWhiteSpace(url) ? "http://localhost:1234/v1" : url.Trim().TrimEnd('/');

    private static string Truncate(string input, int maxChars) =>
        input.Length <= maxChars ? input : input[..maxChars] + "\n...[tronqué]";

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// Parses LLM output into <see cref="AssistantResponse"/>, tolerating fenced JSON, embedded JSON, or plain text.
/// </summary>
public static partial class AssistantResponseParser
{
    public static AssistantResponse Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new AssistantResponse { Reply = "Aucune réponse reçue du modèle." };
        }

        var cleaned = StripReasoningBlocks(raw).Trim();
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return new AssistantResponse { Reply = "Aucune réponse reçue du modèle." };
        }

        var candidate = ExtractJsonCandidate(cleaned);

        if (!string.IsNullOrWhiteSpace(candidate))
        {
            try
            {
                using var doc = JsonDocument.Parse(candidate);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    return ParseJsonObject(doc.RootElement);
                }
            }
            catch
            {
                // Fall back to plain text reply below.
            }
        }

        return new AssistantResponse { Reply = cleaned };
    }

    internal static string StripReasoningBlocks(string input)
    {
        var stripped = ThinkBlockRegex().Replace(input, string.Empty);
        stripped = ThoughtTokenBlockRegex().Replace(stripped, string.Empty);
        return stripped;
    }

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(@"<\|thought\|>.*?(?:<\|end\|>|<\|/thought\|>)", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ThoughtTokenBlockRegex();

    private static AssistantResponse ParseJsonObject(JsonElement root)
    {
        var result = new AssistantResponse
        {
            Reply = GetStringProp(root, "reply") ?? string.Empty,
            EscalateToAntigravity = GetBoolProp(root, "escalate_to_antigravity"),
            AntigravityPrompt = GetStringProp(root, "antigravity_prompt") ?? string.Empty
        };

        if (root.TryGetProperty("actions", out var actionsElem) && actionsElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in actionsElem.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var type = GetStringProp(item, "type");
                if (string.IsNullOrWhiteSpace(type))
                {
                    continue;
                }

                var action = new ProposedAction
                {
                    Type = type,
                    Summary = GetStringProp(item, "summary") ?? type
                };

                if (item.TryGetProperty("args", out var argsElem) && argsElem.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in argsElem.EnumerateObject())
                    {
                        action.Args[prop.Name] = prop.Value.ValueKind switch
                        {
                            JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                            JsonValueKind.Null or JsonValueKind.Undefined => string.Empty,
                            _ => prop.Value.ToString()
                        };
                    }
                }

                result.Actions.Add(action);
            }
        }

        if (string.IsNullOrWhiteSpace(result.Reply) && result.EscalateToAntigravity)
        {
            result.Reply = "Cette tâche dépasse le cadre rapide local — je te recommande de l'envoyer à Antigravity.";
        }
        else if (string.IsNullOrWhiteSpace(result.Reply) && result.Actions.Count > 0)
        {
            result.Reply = result.Actions[0].Summary;
        }

        return result;
    }

    private static string? ExtractJsonCandidate(string text)
    {
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = text.IndexOf('\n');
            var lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline >= 0 && lastFence > firstNewline)
            {
                return text[(firstNewline + 1)..lastFence].Trim();
            }
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return text[start..(end + 1)];
        }

        return null;
    }

    private static string? GetStringProp(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        return null;
    }

    private static bool GetBoolProp(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop))
        {
            return false;
        }

        return prop.ValueKind == JsonValueKind.True ||
               (prop.ValueKind == JsonValueKind.String && bool.TryParse(prop.GetString(), out var b) && b);
    }
}
