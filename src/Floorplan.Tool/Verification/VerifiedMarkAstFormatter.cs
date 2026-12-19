using System.Text.Json.Nodes;
using Floorplan.Spec;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Serializes a parsed <see cref="FloorplanSpec"/> (or parse error) into the canonical
/// <c>verifiedmark-ast/0.3</c> JSON Schema payload.
/// </summary>
internal static class VerifiedMarkAstFormatter
{
    public const string AstSchemaVersion = "verifiedmark-ast/0.3";

    public static JsonObject BuildSuccessPayload(FloorplanSpec spec)
    {
        return new JsonObject
        {
            ["schema_version"] = AstSchemaVersion,
            ["passed"] = true,
            ["profile"] = VerifiedMarkReportFormatter.ProfileId,
            ["spec"] = BuildSpecObject(spec),
            ["diagnostics"] = new JsonArray(),
        };
    }

    public static JsonObject BuildFailurePayload(
        string specLabel,
        string message,
        int? lineNumber = null,
        string stage = "parse")
    {
        var diag = new JsonObject
        {
            ["stage"] = stage,
            ["severity"] = "error",
            ["spec"] = string.IsNullOrWhiteSpace(specLabel) ? "<spec>" : specLabel,
            ["message"] = string.IsNullOrWhiteSpace(message) ? "Failed to parse specification." : message,
        };

        if (lineNumber is > 0)
        {
            diag["line"] = lineNumber.Value;
        }

        return new JsonObject
        {
            ["schema_version"] = AstSchemaVersion,
            ["passed"] = false,
            ["profile"] = VerifiedMarkReportFormatter.ProfileId,
            ["diagnostics"] = new JsonArray(diag),
        };
    }

    private static JsonObject BuildSpecObject(FloorplanSpec spec)
    {
        var obj = new JsonObject
        {
            ["name"] = spec.Name,
            ["description"] = spec.Summary,
            ["document_kind"] = spec.DocumentKind switch
            {
                SpecDocumentKind.Interface => "interface",
                SpecDocumentKind.Tests => "tests",
                _ => "behavior",
            },
            ["permissions"] = BuildPermissionsObject(spec),
            ["limits"] = BuildLimitsObject(spec.Overflow),
            ["constants"] = BuildConstantsArray(spec.Constants),
            ["invariants"] = BuildInvariantsArray(spec.Invariants),
            ["implements"] = BuildImplementsArray(spec.Implements),
            ["imports"] = BuildImportsArray(spec.Imports),
            ["bindings"] = BuildBindingsArray(spec.Bindings),
            ["functions"] = BuildFunctionsArray(spec.Functions),
            ["state_machines"] = BuildStateMachinesArray(spec.StateMachines),
            ["sequences"] = BuildSequencesArray(spec.Sequences),
            ["topology"] = null,
            ["expect_failure"] = BuildExpectFailureObject(spec.ExpectFailure),
        };

        return obj;
    }

    private static JsonObject BuildPermissionsObject(FloorplanSpec spec)
    {
        string mode = spec.PermissionMode switch
        {
            SpecPermissionMode.Only => "only",
            SpecPermissionMode.Allow => "allow",
            SpecPermissionMode.Deny => "deny",
            _ => spec.Permissions.Count > 0 ? "only" : spec.DeniedPermissions.Count > 0 ? "deny" : "unspecified",
        };

        var obj = new JsonObject
        {
            ["mode"] = mode,
            ["capabilities"] = BuildStringArray(spec.Permissions),
        };

        if (spec.DeniedPermissions.Count > 0)
        {
            obj["denied"] = BuildStringArray(spec.DeniedPermissions);
        }

        return obj;
    }

    private static JsonArray BuildStringArray(IReadOnlyList<string> items)
    {
        var arr = new JsonArray();
        foreach (string item in items)
        {
            arr.Add(item);
        }

        return arr;
    }

    private static JsonObject BuildLimitsObject(OverflowMode overflow)
    {
        string overflowName = overflow switch
        {
            OverflowMode.Checked => "checked",
            OverflowMode.BitVec => "bv",
            _ => "unbounded",
        };

        return new JsonObject
        {
            ["overflow"] = overflowName,
            ["directives"] = new JsonObject(),
        };
    }

    private static JsonArray BuildConstantsArray(IReadOnlyList<SpecConstant> constants)
    {
        var arr = new JsonArray();
        foreach (SpecConstant c in constants)
        {
            arr.Add(new JsonObject
            {
                ["name"] = c.Name,
                ["raw_value"] = c.RawValue,
                ["line"] = Math.Max(1, c.LineNumber),
            });
        }

        return arr;
    }

    private static JsonArray BuildInvariantsArray(IReadOnlyList<SpecInvariant> invariants)
    {
        var arr = new JsonArray();
        foreach (SpecInvariant inv in invariants)
        {
            arr.Add(new JsonObject
            {
                ["type_name"] = inv.TypeName,
                ["expression"] = inv.Expression,
                ["line"] = Math.Max(1, inv.LineNumber),
            });
        }

        return arr;
    }

    private static JsonArray BuildImplementsArray(IReadOnlyList<SpecImplements> items)
    {
        var arr = new JsonArray();
        foreach (SpecImplements item in items)
        {
            arr.Add(new JsonObject { ["target"] = item.Target, ["interface"] = item.InterfaceName, ["line"] = Math.Max(1, item.LineNumber) });
        }

        return arr;
    }

    private static JsonArray BuildImportsArray(IReadOnlyList<SpecImport> items)
    {
        var arr = new JsonArray();
        foreach (SpecImport item in items)
        {
            var obj = new JsonObject { ["alias"] = item.Alias, ["path"] = item.Path, ["line"] = Math.Max(1, item.LineNumber) };
            if (item.AllowedCapabilities.Count > 0)
            {
                obj["allow"] = BuildStringArray(item.AllowedCapabilities);
            }

            arr.Add(obj);
        }

        return arr;
    }

    private static JsonArray BuildBindingsArray(IReadOnlyList<SpecBinding> items)
    {
        var arr = new JsonArray();
        foreach (SpecBinding item in items)
        {
            arr.Add(new JsonObject { ["interface"] = item.InterfaceName, ["implementation"] = item.Implementation, ["line"] = Math.Max(1, item.LineNumber) });
        }

        return arr;
    }

    private static JsonArray BuildFunctionsArray(IReadOnlyList<SpecFunction> functions)
    {
        var arr = new JsonArray();
        foreach (SpecFunction fn in functions)
        {
            arr.Add(BuildFunctionObject(fn));
        }

        return arr;
    }

    private static JsonObject BuildFunctionObject(SpecFunction fn)
    {
        var parameters = new JsonArray();
        foreach (SpecParameter p in fn.Parameters)
        {
            parameters.Add(new JsonObject
            {
                ["name"] = p.Name,
                ["type"] = p.TypeName,
            });
        }

        var contracts = new JsonArray();
        foreach (SpecContract c in fn.Contracts)
        {
            var contractObj = new JsonObject
            {
                ["kind"] = c.Kind switch
                {
                    SpecContractKind.Given => "given",
                    SpecContractKind.WhenThen => "when_returns",
                    _ => "returns",
                },
                ["expression"] = c.Expression,
                ["line"] = Math.Max(1, c.LineNumber),
            };
            if (c.Condition is not null)
            {
                contractObj["condition"] = c.Condition;
            }

            contracts.Add(contractObj);
        }

        return new JsonObject
        {
            ["name"] = fn.Name,
            ["parameters"] = parameters,
            ["return_type"] = fn.ReturnType,
            ["line"] = Math.Max(1, fn.LineNumber),
            ["contracts"] = contracts,
            ["examples"] = BuildExamplesObject(fn.Examples),
            ["cases"] = BuildCasesArray(fn.Cases),
            ["scenarios"] = BuildScenariosArray(fn.Scenarios),
            ["fuzz"] = BuildFuzzArray(fn.FuzzProperties),
            ["simulate"] = BuildSimulationsArray(fn.Simulations),
        };
    }

    private static JsonArray BuildSimulationsArray(IReadOnlyList<SpecSimulation> simulations)
    {
        var arr = new JsonArray();
        foreach (SpecSimulation sim in simulations)
        {
            var simObj = new JsonObject
            {
                ["seeds"] = sim.Seeds,
                ["seed_start"] = sim.SeedStart,
                ["properties"] = BuildStringArray(sim.Expressions),
            };
            if (sim.Given.Count > 0)
            {
                simObj["given"] = BuildStringArray(sim.Given);
            }

            if (sim.Faults.Count > 0)
            {
                simObj["faults"] = BuildStringArray(sim.Faults);
            }

            if (sim.Bindings.Count > 0)
            {
                var bindingsArr = new JsonArray();
                foreach (SpecSimulateBinding binding in sim.Bindings)
                {
                    bindingsArr.Add(new JsonObject
                    {
                        ["name"] = binding.Name,
                        ["expression"] = binding.Expression,
                        ["line"] = Math.Max(1, binding.LineNumber),
                    });
                }

                simObj["bindings"] = bindingsArr;
            }

            arr.Add(simObj);
        }

        return arr;
    }

    private static JsonObject? BuildExamplesObject(SpecExampleTable? examples)
    {
        if (examples is null)
        {
            return null;
        }

        var rows = new JsonArray();
        foreach (IReadOnlyList<string> row in examples.Rows)
        {
            rows.Add(BuildStringArray(row));
        }

        return new JsonObject
        {
            ["headers"] = BuildStringArray(examples.Headers),
            ["rows"] = rows,
        };
    }

    private static JsonArray BuildCasesArray(IReadOnlyList<SpecCaseFixture> cases)
    {
        var arr = new JsonArray();
        foreach (SpecCaseFixture c in cases)
        {
            var bindings = new JsonObject();
            foreach (KeyValuePair<string, string> kv in c.Bindings.OrderBy(static p => p.Key, StringComparer.Ordinal))
            {
                bindings[kv.Key] = kv.Value;
            }

            arr.Add(new JsonObject
            {
                ["label"] = c.Label,
                ["bindings"] = bindings,
            });
        }

        return arr;
    }

    private static JsonArray BuildScenariosArray(IReadOnlyList<SpecScenario> scenarios)
    {
        var arr = new JsonArray();
        foreach (SpecScenario s in scenarios)
        {
            var steps = new JsonArray();
            foreach (SpecScenarioStep step in s.Steps)
            {
                steps.Add(new JsonObject
                {
                    ["kind"] = step.Kind.ToLowerInvariant(),
                    ["expression"] = step.Expression,
                });
            }

            arr.Add(new JsonObject
            {
                ["label"] = s.Label,
                ["steps"] = steps,
            });
        }

        return arr;
    }

    private static JsonArray BuildFuzzArray(IReadOnlyList<SpecFuzzProperty> fuzzBlocks)
    {
        var arr = new JsonArray();
        foreach (SpecFuzzProperty f in fuzzBlocks)
        {
            var gens = new JsonObject();
            foreach (SpecFuzzGenerator g in f.Generators)
            {
                gens[g.Name] = g.ElementMin.HasValue && g.ElementMax.HasValue
                    ? FormattableString.Invariant($"{g.Kind}({g.Min}..={g.Max}, {g.ElementMin.Value}..={g.ElementMax.Value})")
                    : FormattableString.Invariant($"{g.Kind}({g.Min}..={g.Max})");
            }

            arr.Add(new JsonObject
            {
                ["runs"] = f.Runs,
                ["generators"] = gens,
                ["properties"] = BuildStringArray(f.Expressions),
            });
        }

        return arr;
    }

    private static JsonArray BuildStateMachinesArray(IReadOnlyList<SpecStateMachine> stateMachines)
    {
        var arr = new JsonArray();
        foreach (SpecStateMachine fsm in stateMachines)
        {
            var lines = new List<string> { "stateDiagram-v2" };
            var referencedStates = new HashSet<string>(StringComparer.Ordinal);
            foreach (string initial in fsm.InitialStates)
            {
                lines.Add($"    [*] --> {initial}");
                referencedStates.Add(initial);
            }

            foreach (SpecStateTransition t in fsm.Transitions)
            {
                lines.Add(t.Label is null ? $"    {t.From} --> {t.To}" : $"    {t.From} --> {t.To} : {t.Label}");
                referencedStates.Add(t.From);
                referencedStates.Add(t.To);
            }

            foreach (string terminal in fsm.TerminalStates)
            {
                lines.Add($"    {terminal} --> [*]");
                referencedStates.Add(terminal);
            }

            foreach (string state in fsm.States)
            {
                if (!referencedStates.Contains(state))
                {
                    lines.Add($"    state {state}");
                }
            }

            arr.Add(new JsonObject
            {
                ["target_method"] = fsm.TargetMethod,
                ["terminal_check"] = fsm.TerminalCheckMethod,
                ["mermaid"] = string.Join("\n", lines),
            });
        }

        return arr;
    }

    private static JsonArray BuildSequencesArray(IReadOnlyList<SpecSequence> sequences)
    {
        var arr = new JsonArray();
        foreach (SpecSequence seq in sequences)
        {
            string mermaid = seq.Lines.Count == 0
                ? "sequenceDiagram"
                : "sequenceDiagram\n" + string.Join("\n", seq.Lines);
            var obj = new JsonObject
            {
                ["label"] = seq.Label,
                ["mermaid"] = mermaid,
            };
            if (seq.Seed is ulong seed)
            {
                obj["seed"] = seed;
            }

            if (seq.DeclaredParticipants.Count > 0)
            {
                var pArr = new JsonArray();
                foreach (SpecSequenceParticipant p in seq.DeclaredParticipants)
                {
                    pArr.Add(new JsonObject
                    {
                        ["alias"] = p.Alias,
                        ["target"] = p.Target,
                    });
                }

                obj["participants"] = pArr;
            }

            arr.Add(obj);
        }

        return arr;
    }

    private static JsonObject? BuildExpectFailureObject(SpecExpectFailure? expectFailure)
    {
        if (expectFailure is null)
        {
            return null;
        }

        return new JsonObject
        {
            ["stage"] = expectFailure.Stage,
            ["contains"] = expectFailure.Contains,
        };
    }
}
