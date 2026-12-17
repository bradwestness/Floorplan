using System.Globalization;
using System.Net;
using System.Text;
using Floorplan.Spec;

namespace Floorplan.Tool.Docs;

/// <summary>
/// Renders a parsed <c>*.cs.v.md</c> <see cref="SpecPageDoc"/> into semantic HTML content
/// (permissions, overflow/auth limits, constants, invariants, Mermaid state machines &amp; sequences,
/// contracts, example tables, fuzz properties, cases, scenarios, and simulations).
/// </summary>
internal static class SpecDocRenderer
{
    public static (string BodyHtml, bool HasMermaid) RenderSpecBody(
        SpecPageDoc specPage,
        IReadOnlyDictionary<string, string> typeLinks)
    {
        FloorplanSpec spec = specPage.Spec;
        var body = new StringBuilder();
        body.Append("<p class=\"crumb\"><a href=\"index.html\">Overview</a> / Specifications / <code>")
            .Append(Enc(specPage.RelativePath)).AppendLine("</code></p>");
        body.Append("<h1><span class=\"kind\">spec</span> ").Append(Enc(spec.Name))
            .Append(" <span class=\"badge\">").Append(Enc(spec.DocumentKind.ToString())).AppendLine("</span></h1>");

        if (!string.IsNullOrWhiteSpace(spec.Summary))
        {
            body.Append("<p class=\"summary\">").Append(Enc(spec.Summary)).AppendLine("</p>");
        }

        RenderPolicyPills(body, spec);
        RenderBoundTypesBanner(body, specPage.BoundTypeFullNames, typeLinks);
        RenderConstants(body, spec.Constants);
        RenderInvariants(body, spec.Invariants);

        bool hasMermaid = spec.StateMachines.Count > 0 || spec.Sequences.Count > 0;
        RenderStateMachines(body, spec.StateMachines);
        RenderSequences(body, spec.Sequences);
        RenderFunctions(body, spec);

        return (body.ToString(), hasMermaid);
    }

    public static string FormatPermissionsBrief(FloorplanSpec spec)
    {
        if (spec.PermissionMode == SpecPermissionMode.Unspecified && spec.Permissions.Count == 0 && spec.DeniedPermissions.Count == 0)
        {
            return "unspecified";
        }

        var parts = new List<string>();
        if (spec.Permissions.Count > 0)
        {
            string prefix = spec.PermissionMode == SpecPermissionMode.Allow ? "Allow" : "Only";
            parts.Add($"{prefix}: {string.Join(", ", spec.Permissions)}");
        }

        if (spec.DeniedPermissions.Count > 0)
        {
            parts.Add($"Deny: {string.Join(", ", spec.DeniedPermissions)}");
        }

        return string.Join("; ", parts);
    }

    private static void RenderPolicyPills(StringBuilder body, FloorplanSpec spec)
    {
        body.AppendLine("<div class=\"pill-row\">");
        foreach (string perm in spec.Permissions)
        {
            string css = string.Equals(perm, "pure", StringComparison.OrdinalIgnoreCase) ? "pill pill-pure" : "pill pill-cap";
            string prefix = spec.PermissionMode == SpecPermissionMode.Allow ? "allow:" : "only:";
            body.Append("  <span class=\"").Append(css).Append("\">").Append(prefix).Append(' ').Append(Enc(perm)).AppendLine("</span>");
        }

        foreach (string denied in spec.DeniedPermissions)
        {
            body.Append("  <span class=\"pill pill-deny\">deny: ").Append(Enc(denied)).AppendLine("</span>");
        }

        if (spec.HasExplicitOverflow)
        {
            string overflowLabel = spec.Overflow == Floorplan.Spec.OverflowMode.BitVec ? "bv" : spec.Overflow.ToString().ToLowerInvariant();
            body.Append("  <span class=\"pill\">overflow: ").Append(Enc(overflowLabel)).AppendLine("</span>");
        }

        if (!string.IsNullOrWhiteSpace(spec.AuthRequirement))
        {
            body.Append("  <span class=\"pill pill-cap\">auth: ").Append(Enc(spec.AuthRequirement)).AppendLine("</span>");
        }

        if (!string.IsNullOrWhiteSpace(spec.TenantRequirement))
        {
            body.Append("  <span class=\"pill pill-cap\">tenant: ").Append(Enc(spec.TenantRequirement)).AppendLine("</span>");
        }

        body.AppendLine("</div>");
    }

    private static void RenderBoundTypesBanner(
        StringBuilder body,
        IReadOnlyList<string> boundTypeFullNames,
        IReadOnlyDictionary<string, string> typeLinks)
    {
        if (boundTypeFullNames.Count == 0)
        {
            return;
        }

        body.Append("<div class=\"spec-banner\"><span>Verified C# implementation: ");
        for (int i = 0; i < boundTypeFullNames.Count; i++)
        {
            if (i > 0)
            {
                body.Append(", ");
            }

            string fullName = boundTypeFullNames[i];
            if (typeLinks.TryGetValue(fullName, out string? url))
            {
                body.Append("<a href=\"").Append(Enc(url)).Append("\"><code>").Append(Enc(fullName)).Append("</code></a>");
            }
            else
            {
                body.Append("<code>").Append(Enc(fullName)).Append("</code>");
            }
        }

        body.AppendLine("</span></div>");
    }

    private static void RenderConstants(StringBuilder body, IReadOnlyList<SpecConstant> constants)
    {
        if (constants.Count == 0)
        {
            return;
        }

        body.AppendLine("<section class=\"card\" id=\"constants\"><h2>Constants</h2><div class=\"table-wrap\"><table><thead><tr><th>Name</th><th>Value</th></tr></thead><tbody>");
        foreach (SpecConstant c in constants)
        {
            body.Append("<tr><td><code>").Append(Enc(c.Name)).Append("</code></td><td><code>")
                .Append(Enc(c.RawValue)).AppendLine("</code></td></tr>");
        }

        body.AppendLine("</tbody></table></div></section>");
    }

    private static void RenderInvariants(StringBuilder body, IReadOnlyList<SpecInvariant> invariants)
    {
        if (invariants.Count == 0)
        {
            return;
        }

        body.AppendLine("<section class=\"card\" id=\"invariants\"><h2>Invariants</h2><ul class=\"contract-list\">");
        foreach (SpecInvariant inv in invariants)
        {
            body.Append("<li><span class=\"contract-kw\">").Append(Enc(inv.TypeName)).Append("</span><code>")
                .Append(Enc(inv.Expression)).AppendLine("</code></li>");
        }

        body.AppendLine("</ul></section>");
    }

    public static void RenderStateMachines(StringBuilder body, IReadOnlyList<SpecStateMachine> machines)
    {
        if (machines.Count == 0)
        {
            return;
        }

        body.AppendLine("<section class=\"card\" id=\"state-machines\"><h2>State Machines</h2>");
        foreach (SpecStateMachine fsm in machines)
        {
            if (!string.IsNullOrWhiteSpace(fsm.TargetMethod))
            {
                body.Append("<p class=\"doc-meta\"><strong>Verified by:</strong> <code>").Append(Enc(fsm.TargetMethod)).Append("</code>");
                if (!string.IsNullOrWhiteSpace(fsm.TerminalCheckMethod))
                {
                    body.Append(" &middot; <strong>Terminal check:</strong> <code>").Append(Enc(fsm.TerminalCheckMethod)).Append("</code>");
                }

                body.AppendLine("</p>");
            }

            body.AppendLine("<pre class=\"mermaid\">");
            body.AppendLine("stateDiagram-v2");
            var referencedStates = new HashSet<string>(StringComparer.Ordinal);
            foreach (string initial in fsm.InitialStates)
            {
                referencedStates.Add(initial);
                body.Append("    [*] --> ").AppendLine(Enc(initial));
            }

            foreach (SpecStateTransition tr in fsm.Transitions)
            {
                referencedStates.Add(tr.From);
                referencedStates.Add(tr.To);
                body.Append("    ").Append(Enc(tr.From)).Append(" --> ").Append(Enc(tr.To));
                if (!string.IsNullOrWhiteSpace(tr.Label))
                {
                    body.Append(" : ").Append(Enc(tr.Label));
                }

                body.AppendLine();
            }

            foreach (string terminal in fsm.TerminalStates)
            {
                referencedStates.Add(terminal);
                body.Append("    ").Append(Enc(terminal)).AppendLine(" --> [*]");
            }

            foreach (string state in fsm.States)
            {
                if (!referencedStates.Contains(state))
                {
                    body.Append("    state ").AppendLine(Enc(state));
                }
            }

            body.AppendLine("</pre>");
        }

        body.AppendLine("</section>");
    }

    private static void RenderSequences(StringBuilder body, IReadOnlyList<SpecSequence> sequences)
    {
        if (sequences.Count == 0)
        {
            return;
        }

        body.AppendLine("<section class=\"card\" id=\"sequences\"><h2>Sequences</h2>");
        foreach (SpecSequence seq in sequences)
        {
            if (!string.IsNullOrWhiteSpace(seq.Label))
            {
                body.Append("<h3>").Append(Enc(seq.Label)).AppendLine("</h3>");
            }

            body.AppendLine("<pre class=\"mermaid\">");
            bool hasHeader = seq.Lines.Any(static l => string.Equals(l.Trim(), "sequenceDiagram", StringComparison.Ordinal));
            if (!hasHeader)
            {
                body.AppendLine("sequenceDiagram");
            }

            foreach (string line in seq.Lines)
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("%%{", StringComparison.Ordinal))
                {
                    continue;
                }

                if (string.Equals(trimmed, "sequenceDiagram", StringComparison.Ordinal))
                {
                    body.AppendLine("sequenceDiagram");
                }
                else
                {
                    body.Append("    ").AppendLine(Enc(line));
                }
            }

            body.AppendLine("</pre>");
        }

        body.AppendLine("</section>");
    }

    private static void RenderFunctions(StringBuilder body, FloorplanSpec spec)
    {
        if (spec.Functions.Count == 0)
        {
            return;
        }

        string sectionHeading = spec.DocumentKind switch
        {
            SpecDocumentKind.Interface => "Interface",
            SpecDocumentKind.Tests => "Tests",
            _ => "Behavior",
        };
        body.Append("<section class=\"card\" id=\"behavior\"><h2>").Append(sectionHeading).AppendLine("</h2>");

        var usedAnchors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SpecFunction fn in spec.Functions)
        {
            string anchorId = DocExtractor.AllocateUniqueAnchor("fn", fn.Name, usedAnchors);
            string signature = FormatFunctionSignature(fn);
            body.Append("<article class=\"member-item\" id=\"").Append(Enc(anchorId)).AppendLine("\">");
            body.Append("<div class=\"member-head\"><pre class=\"member-sig\"><code>")
                .Append(CSharpSyntaxHighlighter.Highlight(signature)).AppendLine("</code></pre></div>");

            RenderContracts(body, fn.Contracts);
            RenderExampleTable(body, fn.Examples);
            RenderFuzzProperties(body, fn.FuzzProperties);
            RenderCases(body, fn.Cases);
            RenderScenarios(body, fn.Scenarios);
            RenderSimulations(body, fn.Simulations);
            body.AppendLine("</article>");
        }

        body.AppendLine("</section>");
    }

    private static void RenderContracts(StringBuilder body, IReadOnlyList<SpecContract> contracts)
    {
        if (contracts.Count == 0)
        {
            return;
        }

        body.AppendLine("<div class=\"doc-block\"><div class=\"doc-label\">Contracts</div><ul class=\"contract-list\">");
        foreach (SpecContract c in contracts)
        {
            if (c.Kind == SpecContractKind.Given)
            {
                body.Append("<li><span class=\"contract-kw\">Given</span><code>").Append(Enc(c.Expression)).AppendLine("</code></li>");
            }
            else if (c.Kind == SpecContractKind.WhenThen)
            {
                body.Append("<li><span class=\"contract-kw\">When</span><code>").Append(Enc(c.Condition ?? string.Empty))
                    .Append("</code> <span class=\"contract-kw\">then</span><code>").Append(Enc(c.Expression)).AppendLine("</code></li>");
            }
            else
            {
                body.Append("<li><span class=\"contract-kw\">Returns</span><code>").Append(Enc(c.Expression)).AppendLine("</code></li>");
            }
        }

        body.AppendLine("</ul></div>");
    }

    private static void RenderExampleTable(StringBuilder body, SpecExampleTable? table)
    {
        if (table is null || table.Rows.Count == 0)
        {
            return;
        }

        body.AppendLine("<div class=\"doc-block\"><div class=\"doc-label\">Examples</div><div class=\"table-wrap\"><table><thead><tr>");
        foreach (string header in table.Headers)
        {
            body.Append("<th><code>").Append(Enc(header)).Append("</code></th>");
        }

        body.AppendLine("</tr></thead><tbody>");
        foreach (IReadOnlyList<string> row in table.Rows)
        {
            body.Append("<tr>");
            foreach (string cell in row)
            {
                body.Append("<td><code>").Append(Enc(cell)).Append("</code></td>");
            }

            body.AppendLine("</tr>");
        }

        body.AppendLine("</tbody></table></div></div>");
    }

    private static void RenderFuzzProperties(StringBuilder body, IReadOnlyList<SpecFuzzProperty> fuzzProps)
    {
        foreach (SpecFuzzProperty fuzz in fuzzProps)
        {
            string gens = string.Join(
                ", ",
                fuzz.Generators.Select(static g => string.Create(CultureInfo.InvariantCulture, $"{g.Name}: {g.Kind}({g.Min}..={g.Max})")));
            body.Append("<div class=\"doc-block\"><div class=\"doc-label\">Fuzz (")
                .Append(fuzz.Runs.ToString(CultureInfo.InvariantCulture))
                .Append(" runs");
            if (gens.Length > 0)
            {
                body.Append(", ").Append(Enc(gens));
            }

            body.AppendLine(")</div><ul class=\"contract-list\">");
            foreach (string expr in fuzz.Expressions)
            {
                body.Append("<li><code>").Append(Enc(expr)).AppendLine("</code></li>");
            }

            body.AppendLine("</ul></div>");
        }
    }

    private static void RenderCases(StringBuilder body, IReadOnlyList<SpecCaseFixture> cases)
    {
        foreach (SpecCaseFixture c in cases)
        {
            body.Append("<div class=\"doc-block\"><div class=\"doc-label\">Case: ").Append(Enc(c.Label))
                .AppendLine("</div><dl class=\"doc-dl\">");
            foreach (KeyValuePair<string, string> kv in c.Bindings.OrderBy(static p => p.Key, StringComparer.Ordinal))
            {
                body.Append("<dt><code>").Append(Enc(kv.Key)).Append("</code></dt><dd><code>")
                    .Append(Enc(kv.Value)).AppendLine("</code></dd>");
            }

            body.AppendLine("</dl></div>");
        }
    }

    private static void RenderScenarios(StringBuilder body, IReadOnlyList<SpecScenario> scenarios)
    {
        foreach (SpecScenario sc in scenarios)
        {
            body.Append("<div class=\"doc-block\"><div class=\"doc-label\">Scenario: ").Append(Enc(sc.Label))
                .AppendLine("</div><ul class=\"contract-list\">");
            foreach (SpecScenarioStep step in sc.Steps)
            {
                body.Append("<li><span class=\"contract-kw\">").Append(Enc(step.Kind)).Append("</span><code>")
                    .Append(Enc(step.Expression)).AppendLine("</code></li>");
            }

            body.AppendLine("</ul></div>");
        }
    }

    private static void RenderSimulations(StringBuilder body, IReadOnlyList<SpecSimulation> simulations)
    {
        foreach (SpecSimulation sim in simulations)
        {
            body.Append("<div class=\"doc-block\"><div class=\"doc-label\">Simulate (")
                .Append(sim.Seeds.ToString(CultureInfo.InvariantCulture))
                .Append(" seeds, seed_start: ")
                .Append(sim.SeedStart.ToString(CultureInfo.InvariantCulture))
                .AppendLine(")</div><ul class=\"contract-list\">");
            foreach (string given in sim.Given)
            {
                body.Append("<li><span class=\"contract-kw\">Given</span><code>").Append(Enc(given)).AppendLine("</code></li>");
            }

            foreach (string fault in sim.Faults)
            {
                body.Append("<li><span class=\"contract-kw\">Fault</span><code>").Append(Enc(fault)).AppendLine("</code></li>");
            }

            foreach (string expr in sim.Expressions)
            {
                body.Append("<li><span class=\"contract-kw\">Assert</span><code>").Append(Enc(expr)).AppendLine("</code></li>");
            }

            body.AppendLine("</ul></div>");
        }
    }

    private static string FormatFunctionSignature(SpecFunction fn)
    {
        string parameters = string.Join(", ", fn.Parameters.Select(static p => $"{p.TypeName} {p.Name}"));
        return $"{fn.ReturnType} {fn.Name}({parameters})";
    }

    private static string Enc(string text) => WebUtility.HtmlEncode(text);
}
