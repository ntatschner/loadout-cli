namespace Loadout.Models.Ideas;

/// <summary>
/// The shape an agent's answer to a round of refinement must take.
/// </summary>
/// <remarks>
/// <para>
/// One shape for every round, rather than one for questions and one for the
/// plan. What the round is for is said in the prompt; what comes back is either
/// questions, or a plan, or both, and the record takes whatever is there. A
/// second schema would be a second thing to keep in step with the reader, for
/// no reason the agent would notice.
/// </para>
/// <para>
/// No <c>$schema</c> key, for the reason <c>ReportSchema</c> gives: Claude Code's
/// validator refuses one naming draft 2020-12.
/// </para>
/// </remarks>
public static class IdeaSchema
{
    /// <summary>The contract every answer names, so a stale one is refused rather than misread.</summary>
    public const string Version = "idea/4";

    /// <summary>
    /// The contracts before this one, still read. idea/1 had no done-when on
    /// the plan, idea/2 no reference or context on a question, and idea/3 no
    /// level and no concerns: the same shape, less those fields, so an answer
    /// naming any of them is read with them empty.
    /// </summary>
    public static readonly IReadOnlyList<string> Earlier = ["idea/3", "idea/2", "idea/1"];

    /// <summary>The schema for <see cref="Version"/>.</summary>
    /// <remarks>
    /// idea/3 with a top-level <c>level</c> and <c>plan.concerns</c>. The level
    /// is the agent saying back which objectivity level it worked at, so a
    /// round that ignored the one it was sent can be noticed. Concerns are
    /// required on a plan, as additions are, and may be empty: making the
    /// field required makes the agent decide, rather than forget, that there
    /// is nothing to raise.
    /// <para>
    /// <c>type</c> stays optional: an answer without it says nothing about
    /// the type, which is what a round from before there were types meant.
    /// </para>
    /// </remarks>
    public const string Version4 = """
        {
          "title": "idea/4",
          "type": "object",
          "additionalProperties": false,
          "required": ["contract", "level", "understanding", "questions"],
          "properties": {
            "contract": { "const": "idea/4" },
            "level": { "enum": ["as-asked", "balanced", "challenge"] },
            "understanding": { "type": "string" },
            "type": { "enum": ["new-project", "feature", "bug-fix", "ci-cd", "release", "docs", "maintenance"] },
            "questions": { "type": "array", "items": {
              "type": "object", "additionalProperties": false, "required": ["question", "why", "options", "recommendation", "relatesTo", "context"],
              "properties": {
                "question": { "type": "string" },
                "why": { "type": "string" },
                "options": { "type": "array", "items": { "type": "string" } },
                "recommendation": { "type": "string" },
                "relatesTo": { "type": "string" },
                "context": { "type": "string" } } } },
            "plan": {
              "type": "object", "additionalProperties": false, "required": ["title", "layers", "additions", "concerns", "project"],
              "properties": {
                "title": { "type": "string" },
                "layers": { "type": "array", "items": {
                  "type": "object", "additionalProperties": false, "required": ["name", "purpose", "options"],
                  "properties": {
                    "name": { "type": "string" },
                    "purpose": { "type": "string" },
                    "options": { "type": "array", "minItems": 1, "items": {
                      "type": "object", "additionalProperties": false, "required": ["title", "detail", "pros", "cons", "recommended"],
                      "properties": {
                        "title": { "type": "string" },
                        "detail": { "type": "string" },
                        "pros": { "type": "array", "items": { "type": "string" } },
                        "cons": { "type": "array", "items": { "type": "string" } },
                        "recommended": { "type": "boolean" } } } } } } },
                "additions": { "type": "array", "items": {
                  "type": "object", "additionalProperties": false, "required": ["title", "why"],
                  "properties": {
                    "title": { "type": "string" },
                    "why": { "type": "string" } } } },
                "concerns": { "type": "array", "items": {
                  "type": "object", "additionalProperties": false, "required": ["what", "why", "insteadDo", "layer", "option", "sources"],
                  "properties": {
                    "what": { "type": "string" },
                    "why": { "type": "string" },
                    "insteadDo": { "type": "string" },
                    "layer": { "type": "string" },
                    "option": { "type": "string" },
                    "sources": { "type": "array", "items": { "type": "string" } } } } },
                "project": {
                  "type": "object", "additionalProperties": false, "required": ["slug", "is_new", "name", "reason"],
                  "properties": {
                    "slug": { "type": "string" },
                    "is_new": { "type": "boolean" },
                    "name": { "type": "string" },
                    "reason": { "type": "string" } } },
                "doneWhen": { "type": "array", "items": { "type": "string" } } } }
          }
        }
        """;
}
