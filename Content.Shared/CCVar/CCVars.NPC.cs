using Robust.Shared.Configuration;

namespace Content.Shared.CCVar;

public sealed partial class CCVars
{
    public static readonly CVarDef<int> NPCMaxUpdates =
        CVarDef.Create("npc.max_updates", 128);

    public static readonly CVarDef<bool> NPCEnabled = CVarDef.Create("npc.enabled", true);

    /// <summary>
    ///     Should NPCs pathfind when steering. For debug purposes.
    /// </summary>
    public static readonly CVarDef<bool> NPCPathfinding = CVarDef.Create("npc.pathfinding", true);

    /// <summary>
    ///     Whether NPC gardeners use Ollama LLM for natural conversation responses.
    ///     When false, uses template-based responses instead.
    /// </summary>
    public static readonly CVarDef<bool> NpcLlmEnabled =
        CVarDef.Create("npc.llm_enabled", false, CVar.SERVERONLY);

    /// <summary>
    ///     URL of the Ollama API endpoint.
    /// </summary>
    public static readonly CVarDef<string> NpcLlmUrl =
        CVarDef.Create("npc.llm_url", "http://localhost:11434", CVar.SERVERONLY);

    /// <summary>
    ///     Ollama model name to use for NPC conversation.
    /// </summary>
    public static readonly CVarDef<string> NpcLlmModel =
        CVarDef.Create("npc.llm_model", "mistral", CVar.SERVERONLY);

    /// <summary>
    ///     Maximum tokens for LLM response generation.
    /// </summary>
    public static readonly CVarDef<int> NpcLlmMaxTokens =
        CVarDef.Create("npc.llm_max_tokens", 80, CVar.SERVERONLY);
}
