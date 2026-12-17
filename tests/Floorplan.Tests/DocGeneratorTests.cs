using System.Text.Json;
using Floorplan.Tool;
using Floorplan.Tool.Docs;

namespace Floorplan.Tests;

public sealed class DocGeneratorTests
{
    [Fact]
    public async Task DocCommand_GeneratesCompleteApiAndSpecHtmlSiteWithFerrousFeatures()
    {
        string root = CreateTempDir();
        string outputDir = Path.Combine(root, "out-docs");
        string logoFile = Path.Combine(root, "brand.png");
        try
        {
            File.WriteAllBytes(logoFile, [137, 80, 78, 71]);

            File.WriteAllText(Path.Combine(root, "BillingRules.cs.v.md"), """
                # Billing/OrderRules

                Formal pricing and lifecycle rules for `<orders>` & discounts.

                ## Permissions
                - Only: `pure`
                - Auth: `authenticated`
                - Tenant: `required`

                ## Limits
                - Overflow: checked

                ## Constants
                - `MAX_DISCOUNT = 50`

                ## Invariants
                - `Money`: `Cents >= 0`

                ## State Machine
                - Verify: `Transition`
                - Terminal check: `IsTerminal`

                ```mermaid
                stateDiagram-v2
                    [*] --> Draft
                    Draft --> Paid : Pay
                    Paid --> [*]
                ```

                ## Sequence: Checkout Flow
                ```mermaid
                sequenceDiagram
                    Client->>OrderShell: Submit
                    OrderShell-->>Client: Receipt
                ```

                ## Behavior

                ### `ApplyDiscount(total: int, pct: int) -> int`

                - Given `total >= 0 and pct >= 0 and pct <= MAX_DISCOUNT`
                - When `pct == 0`, returns `result == total`
                - Returns `result >= 0`

                | total | pct | returns |
                | --- | --- | --- |
                | 100 | 0 | 100 |
                | 100 | 20 | 80 |

                #### Fuzz (10 runs, `v`: int(0..=100))
                - `ApplyDiscount(v, 0) == v`

                #### Case: zero total
                - `total`: `0`
                - `pct`: `10`
                - `returns`: `0`
                """);

            File.WriteAllText(Path.Combine(root, "OrderShell.cs.v.md"), """
                # Billing/OrderShell

                Stateful checkout shell.

                ## Permissions
                - Allow: `db`
                - Deny: `http`

                ## Behavior

                ### `Submit(id: string) -> bool`

                #### Scenario: persists order
                - Given `db["o:1"] is absent`
                - When `Submit("1")`
                - Then `returns == true`

                #### Simulate (5 seeds, seed_start: 10)
                - Given `db["o:1"] is absent`
                - Fault `http fail_rate = 0.5`
                - `Submit("1") == true`
                """);

            File.WriteAllText(Path.Combine(root, "Broken.cs.v.md"), "# Bad\n## Permissions\n- Auth: bogus\n");

            File.WriteAllText(Path.Combine(root, "BillingPart1.g.cs"), """
                using Floorplan;

                namespace Billing;

                /// <summary>Base pricing contract with <c>pure</c> semantics.</summary>
                public interface IPricer
                {
                    /// <summary>Computes discounted price.</summary>
                    /// <param name="total">Total cents.</param>
                    /// <returns>Discounted cents.</returns>
                    int Compute(int total);
                }

                /// <summary>Order pricing core referencing <see cref="Money"/> and <see langword="null"/>.<para>Deterministic.</para></summary>
                /// <remarks>Verified via Z3.</remarks>
                /// <example>
                /// <code>
                /// int x = OrderRules.ApplyDiscount(100, 10);
                /// </code>
                /// </example>
                [FloorplanSpec("BillingRules.cs.v.md")]
                public partial class OrderRules : IPricer
                {
                    /// <summary>Maximum discount cap.</summary>
                    public const int MaxDiscount = 50;

                    /// <summary>Version label.</summary>
                    public static readonly string Label = "v1";

                    /// <summary>Default constructor.</summary>
                    public OrderRules() { }

                    /// <inheritdoc />
                    public int Compute(int total) => total;

                    /// <summary>Nested status enum.</summary>
                    public enum Status
                    {
                        /// <summary>Initial state.</summary>
                        Draft = 0,
                        /// <summary>Paid state.</summary>
                        Paid = 1,
                    }
                }
                """);

            File.WriteAllText(Path.Combine(root, "BillingPart2.g.cs"), """
                using System;
                using Floorplan;

                namespace Billing;

                public partial class OrderRules
                {
                    /// <summary>Applies a percentage discount.</summary>
                    /// <typeparam name="T">Tag type.</typeparam>
                    /// <param name="total">Gross amount in cents.</param>
                    /// <param name="pct">Discount percent.</param>
                    /// <returns>Net amount in <paramref name="total"/> units.</returns>
                    /// <exception cref="ArgumentOutOfRangeException">Thrown when out of range.</exception>
                    [FloorplanUnchecked]
                    public static int ApplyDiscount<T>(int total, int pct) where T : struct => total - (total * pct / 100);
                }

                /// <summary>Immutable money amount.</summary>
                /// <value>Non-negative cents.</value>
                public readonly record struct Money(int Cents)
                {
                    /// <summary>Amount in cents.</summary>
                    public int Amount => Cents;
                }

                /// <!DOCTYPE x [ <!ENTITY bomb "boom"> ]>
                /// <summary>Shell with DTD comment fallback &amp; capability badge.</summary>
                [FloorplanSpec("OrderShell.cs.v.md")]
                [FloorplanCapability(Capability = "db")]
                public sealed class OrderShell
                {
                    /// <summary>Submits an order.</summary>
                    public bool Submit(string id) => id.Length > 0;
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int exitCode = await Program.RunAsync(
                ["doc", root, "--output", outputDir, "--title", "Billing Docs", "--logo", logoFile],
                stdout,
                stderr);

            Assert.Equal(0, exitCode);
            Assert.True(stdout.ToString().Contains("2 specification(s)", StringComparison.Ordinal), $"stdout={stdout}\nstderr={stderr}");
            Assert.Contains("5 public type(s)", stdout.ToString(), StringComparison.Ordinal);
            Assert.Contains("WARN  Skipped spec", stderr.ToString(), StringComparison.Ordinal);

            // Assets & logo
            string cssFile = Path.Combine(outputDir, $"styles.{DocAssets.StylesHash}.css");
            string jsFile = Path.Combine(outputDir, $"search.{DocAssets.ScriptHash}.js");
            Assert.True(File.Exists(cssFile));
            Assert.True(File.Exists(jsFile));
            Assert.True(File.Exists(Path.Combine(outputDir, "logo.png")));

            string css = File.ReadAllText(cssFile);
            Assert.Contains("[data-theme=\"light\"]", css, StringComparison.Ordinal);
            Assert.Contains("[data-theme=\"dark\"]", css, StringComparison.Ordinal);
            Assert.Contains("prefers-color-scheme: light", css, StringComparison.Ordinal);
            Assert.Contains("scrollbar-width: thin", css, StringComparison.Ordinal);
            Assert.Contains("::-webkit-scrollbar", css, StringComparison.Ordinal);
            Assert.Contains("pre.mermaid", css, StringComparison.Ordinal);

            string js = File.ReadAllText(jsFile);
            Assert.Contains("localStorage.getItem(THEME_KEY)", js, StringComparison.Ordinal);
            Assert.Contains("document.createElement", js, StringComparison.Ordinal);
            Assert.DoesNotContain("resultsEl.innerHTML", js, StringComparison.Ordinal);

            // Index page features: footer with Floorplan link & version, theme toggle, specs & API tables.
            string indexHtml = File.ReadAllText(Path.Combine(outputDir, "index.html"));
            Assert.Contains("Billing Docs", indexHtml, StringComparison.Ordinal);
            Assert.Contains("id=\"theme-toggle\"", indexHtml, StringComparison.Ordinal);
            Assert.Contains("https://floorplan.westness.cc/", indexHtml, StringComparison.Ordinal);
            Assert.Contains($"v{DocRenderer.ToolVersion}", indexHtml, StringComparison.Ordinal);
            Assert.Contains("<code>dotnet fp doc</code>", indexHtml, StringComparison.Ordinal);
            Assert.Contains("spec-billing-orderrules.html", indexHtml, StringComparison.Ordinal);
            Assert.Contains("Billing.OrderRules.html", indexHtml, StringComparison.Ordinal);
            Assert.Contains("<details open><summary><svg class=\"sidebar-chevron\"", indexHtml, StringComparison.Ordinal);
            Assert.Contains("<span>Billing</span></summary>", indexHtml, StringComparison.Ordinal);
            Assert.Contains("title=\"Billing/OrderRules\">OrderRules</a>", indexHtml, StringComparison.Ordinal);
            Assert.DoesNotContain("mermaid.esm.min.mjs", indexHtml, StringComparison.Ordinal);

            // Spec page: contracts, constants, invariants, Mermaid stateDiagram & sequenceDiagram, examples, fuzz, cases, bound type link!
            string specHtml = File.ReadAllText(Path.Combine(outputDir, "spec-billing-orderrules.html"));
            Assert.Contains("stateDiagram-v2", specHtml, StringComparison.Ordinal);
            Assert.Contains("sequenceDiagram", specHtml, StringComparison.Ordinal);
            Assert.Contains("mermaid.esm.min.mjs", specHtml, StringComparison.Ordinal);
            Assert.Contains("MAX_DISCOUNT", specHtml, StringComparison.Ordinal);
            Assert.Contains("Cents &gt;= 0", specHtml, StringComparison.Ordinal);
            Assert.Contains("ApplyDiscount", specHtml, StringComparison.Ordinal);
            Assert.Contains("Fuzz (10 runs", specHtml, StringComparison.Ordinal);
            Assert.Contains("Case: zero total", specHtml, StringComparison.Ordinal);
            Assert.Contains("href=\"Billing.OrderRules.html\"", specHtml, StringComparison.Ordinal);
            Assert.Contains("auth: authenticated", specHtml, StringComparison.Ordinal);
            Assert.Contains("tenant: required", specHtml, StringComparison.Ordinal);

            // Shell spec page: allow/deny pills, Scenario, Simulate.
            string shellSpecHtml = File.ReadAllText(Path.Combine(outputDir, "spec-billing-ordershell.html"));
            Assert.Contains("allow: db", shellSpecHtml, StringComparison.Ordinal);
            Assert.Contains("deny: http", shellSpecHtml, StringComparison.Ordinal);
            Assert.Contains("Scenario: persists order", shellSpecHtml, StringComparison.Ordinal);
            Assert.Contains("Simulate (5 seeds, seed_start: 10)", shellSpecHtml, StringComparison.Ordinal);
            Assert.Contains("http fail_rate = 0.5", shellSpecHtml, StringComparison.Ordinal);

            // Type page: merged partial members, <inheritdoc/>, <see cref> linked to Money, syntax highlighting, governing spec link & bound Mermaid FSM!
            string typeHtml = File.ReadAllText(Path.Combine(outputDir, "Billing.OrderRules.html"));
            Assert.Contains("href=\"spec-billing-orderrules.html\"", typeHtml, StringComparison.Ordinal);
            Assert.Contains("href=\"Billing.Money.html\"", typeHtml, StringComparison.Ordinal);
            Assert.Contains("Computes discounted price.", typeHtml, StringComparison.Ordinal);
            Assert.Contains("MaxDiscount", typeHtml, StringComparison.Ordinal);
            Assert.Contains("ApplyDiscount", typeHtml, StringComparison.Ordinal);
            Assert.Contains("ArgumentOutOfRangeException", typeHtml, StringComparison.Ordinal);
            Assert.Contains("tok-kw", typeHtml, StringComparison.Ordinal);
            Assert.Contains("stateDiagram-v2", typeHtml, StringComparison.Ordinal);
            Assert.Contains("mermaid.esm.min.mjs", typeHtml, StringComparison.Ordinal);

            // Search index includes specs, behaviors, types, and members.
            using JsonDocument searchDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outputDir, "search.json")));
            List<string> names = [.. searchDoc.RootElement.EnumerateArray().Select(static e => e.GetProperty("name").GetString() ?? string.Empty)];
            Assert.Contains("Billing/OrderRules", names);
            Assert.Contains("Billing/OrderRules.ApplyDiscount", names);
            Assert.Contains("Billing.OrderRules", names);
            Assert.Contains("OrderRules.ApplyDiscount", names);
            Assert.Contains("OrderRules.Status.Draft", names);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DocCommand_ValidatesCliOptionsAndSupportsSingleFileAndRepoDogfood()
    {
        string temp = CreateTempDir();
        try
        {
            // --help
            using var helpOut = new StringWriter();
            using var helpErr = new StringWriter();
            Assert.Equal(0, await Program.RunAsync(["doc", "--help"], helpOut, helpErr));
            Assert.Contains("Usage: dotnet fp doc", helpOut.ToString(), StringComparison.Ordinal);

            // Invalid CLI args -> exit code 2
            foreach (string[] badArgs in new[]
            {
                new[] { "doc", "--output" },
                new[] { "doc", "--title" },
                new[] { "doc", "--logo" },
                new[] { "doc", "--bogus" },
                new[] { "doc", temp, "extra" },
            })
            {
                using var o = new StringWriter();
                using var e = new StringWriter();
                Assert.Equal(2, await Program.RunAsync(badArgs, o, e));
            }

            // Missing path / missing logo -> exit code 1
            using (var o = new StringWriter())
            using (var e = new StringWriter())
            {
                Assert.Equal(1, await Program.RunAsync(["doc", Path.Combine(temp, "does-not-exist")], o, e));
                Assert.Contains("Path not found", e.ToString(), StringComparison.Ordinal);
            }

            using (var o = new StringWriter())
            using (var e = new StringWriter())
            {
                Assert.Equal(1, await Program.RunAsync(["doc", temp, "--logo", Path.Combine(temp, "missing.png")], o, e));
                Assert.Contains("Logo file not found", e.ToString(), StringComparison.Ordinal);
            }

            // Single .cs.v.md file input
            string singleSpec = Path.Combine(temp, "Solo.cs.v.md");
            File.WriteAllText(singleSpec, "# Solo/Rules\n## Permissions\n- Only: `pure`\n## Behavior\n### `Id(x: int) -> int`\n- Returns `result == x`\n");
            string singleOut = Path.Combine(temp, "solo-out");
            using (var o = new StringWriter())
            using (var e = new StringWriter())
            {
                Assert.Equal(0, await Program.RunAsync(["doc", singleSpec, "-o", singleOut, "-t", "Solo"], o, e));
                Assert.True(File.Exists(Path.Combine(singleOut, "spec-solo-rules.html")));
            }

            // Dogfood against Floorplan's own src/ directory!
            string repoRoot = FindRepoRoot();
            string repoSrc = Path.Combine(repoRoot, "src");
            string repoIcon = Path.Combine(repoRoot, "assets", "icon.png");
            string dogfoodOut = Path.Combine(temp, "floorplan-site");
            using (var o = new StringWriter())
            using (var e = new StringWriter())
            {
                int code = await Program.RunAsync(
                    ["doc", repoSrc, "--output", dogfoodOut, "--title", "Floorplan API & Spec Reference", "--logo", repoIcon],
                    o,
                    e);
                Assert.Equal(0, code);
                Assert.True(File.Exists(Path.Combine(dogfoodOut, "index.html")));
                Assert.True(File.Exists(Path.Combine(dogfoodOut, "Floorplan.Spec.FloorplanSpec.html")));
                Assert.True(File.Exists(Path.Combine(dogfoodOut, "Floorplan.Tool.CliRoutingRules.html")));
                Assert.True(File.Exists(Path.Combine(dogfoodOut, "spec-floorplan-tool-cliroutingrules.html")));

                string dogfoodIndex = File.ReadAllText(Path.Combine(dogfoodOut, "index.html"));
                Assert.Contains("<span>Floorplan.Tool</span></summary>", dogfoodIndex, StringComparison.Ordinal);
                Assert.Contains("<span>Floorplan.Verification</span></summary>", dogfoodIndex, StringComparison.Ordinal);
            }

            // Dogfood against samples/MusicStore/src (published at /examples/musicstore/)!
            string musicStoreSrc = Path.Combine(repoRoot, "samples", "MusicStore", "src");
            string musicStoreOut = Path.Combine(temp, "musicstore-site");
            using (var o = new StringWriter())
            using (var e = new StringWriter())
            {
                int code = await Program.RunAsync(
                    ["doc", musicStoreSrc, "--output", musicStoreOut, "--title", "MusicStore API & Spec Reference", "--logo", repoIcon],
                    o,
                    e);
                Assert.Equal(0, code);

                string msIndex = File.ReadAllText(Path.Combine(musicStoreOut, "index.html"));
                Assert.Contains("<span>MusicStore.Catalog</span></summary>", msIndex, StringComparison.Ordinal);
                Assert.Contains("<span>MusicStore.Orders</span></summary>", msIndex, StringComparison.Ordinal);
                Assert.Contains("<span>MusicStore.Security</span></summary>", msIndex, StringComparison.Ordinal);
                Assert.Contains("<span>MusicStore.Services</span></summary>", msIndex, StringComparison.Ordinal);

                string lifecycleSpec = File.ReadAllText(Path.Combine(musicStoreOut, "spec-musicstore-orders-orderlifecycle.html"));
                Assert.Contains("stateDiagram-v2", lifecycleSpec, StringComparison.Ordinal);
                Assert.Contains("mermaid.esm.min.mjs", lifecycleSpec, StringComparison.Ordinal);

                string lifecycleType = File.ReadAllText(Path.Combine(musicStoreOut, "MusicStore.Core.Orders.OrderLifecycle.html"));
                Assert.Contains("stateDiagram-v2", lifecycleType, StringComparison.Ordinal);
                Assert.Contains("mermaid.esm.min.mjs", lifecycleType, StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task DocCommand_HandlesCollisionsSubdirSpecsPrivateInterfaceMembersLogoSafetyAndPlainTextSee()
    {
        string root = CreateTempDir();
        string outputDir = Path.Combine(root, "site");
        try
        {
            string ordersDir = Path.Combine(root, "Orders");
            string billingDir = Path.Combine(root, "Billing");
            Directory.CreateDirectory(ordersDir);
            Directory.CreateDirectory(billingDir);
            Directory.CreateDirectory(outputDir);

            // Same-file logo inside output directory must NOT truncate to 0 bytes!
            string inPlaceLogo = Path.Combine(outputDir, "logo.png");
            File.WriteAllBytes(inPlaceLogo, [137, 80, 78, 71, 13, 10, 26, 10]);

            // Duplicate spec filenames in different subdirectories.
            File.WriteAllText(Path.Combine(ordersDir, "Rules.cs.v.md"), """
                # Orders/Rules
                Orders rules.
                ## Permissions
                - Only: `pure`
                ## Sequence: Safe Seq
                ```mermaid
                sequenceDiagram
                    %%{init: {'theme':'evil'}}%%
                    A->>B: Ping
                ```
                ## Behavior
                ### `Run(x: int) -> int`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(billingDir, "Rules.cs.v.md"), """
                # Billing/Rules
                Billing rules.
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Run(x: int) -> int`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(root, "GlobalRules.cs.v.md"), """
                # GlobalRules
                Top-level spec without namespace.
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Id(x: int) -> int`
                - Returns `result == x`
                """);
            File.WriteAllText(Path.Combine(root, "DotRules.cs.v.md"), """
                # Acme.Core.DotRules
                Dot-separated spec namespace.
                ## Permissions
                - Only: `pure`
                ## Behavior
                ### `Id(x: int) -> int`
                - Returns `result == x`
                """);

            File.WriteAllText(Path.Combine(ordersDir, "OrdersRules.g.cs"), """
                using Floorplan;
                namespace Demo.Orders;
                [FloorplanSpec("Rules.cs.v.md")]
                public static class OrdersRules { public static int Run(int x) => x; }
                """);
            File.WriteAllText(Path.Combine(billingDir, "BillingRules.g.cs"), """
                using Floorplan;
                namespace Demo.Billing;
                [FloorplanSpec("Rules.cs.v.md")]
                public static class BillingRules { public static int Run(int x) => x; }
                """);

            // Edge cases: global `index` class, generic attr with slash, Result vs Result<T>, private interface member, overloads, <see cref> in summary!
            File.WriteAllText(Path.Combine(root, "EdgeCases.cs"), """
                using System;

                /// <summary>Global type named index must not overwrite index.html.</summary>
                public sealed class index { }

                namespace Demo;

                [AttributeUsage(AttributeTargets.GenericParameter)]
                public sealed class TagAttribute(string value) : Attribute
                {
                    public string Value { get; } = value;
                }

                /// <summary>Box with attribute containing slash and comment.</summary>
                public sealed class Box<[Tag("a/b")] T> { }

                /// <summary>Non-generic result type.</summary>
                public sealed class Result { }

                /// <summary>Generic result wrapping <see cref="Result"/> and <see langword="true"/>.</summary>
                public sealed class Result<T>
                {
                    /// <summary>First overload.</summary>
                    public void Load(int x) { }

                    /// <summary>Second overload.</summary>
                    public void Load(string s) { }
                }

                /// <summary>Interface with hidden private/internal helpers.</summary>
                public interface IService
                {
                    /// <summary>Public API method.</summary>
                    void Execute();

                    private void SecretHelper() { }
                    internal void InternalHelper() { }
                }
                """);

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            int code = await Program.RunAsync(
                ["doc", root, "--output", outputDir, "--title", "Edge Docs", "--logo", inPlaceLogo],
                stdout,
                stderr);
            Assert.Equal(0, code);

            // In-place logo preserved intact!
            Assert.Equal(8, new FileInfo(inPlaceLogo).Length);

            // `index.html` is STILL the overview landing page (not clobbered by `public sealed class index`).
            string indexHtml = File.ReadAllText(Path.Combine(outputDir, "index.html"));
            Assert.Contains("<h1>Edge Docs</h1>", indexHtml, StringComparison.Ordinal);
            Assert.Contains("<span>(global)</span></summary>", indexHtml, StringComparison.Ordinal);
            Assert.Contains("<span>Acme.Core</span></summary>", indexHtml, StringComparison.Ordinal);
            Assert.Contains("title=\"Acme.Core.DotRules\">DotRules</a>", indexHtml, StringComparison.Ordinal);

            // Duplicate Rules.cs.v.md linked to their own respective specs!
            string ordersTypeHtml = File.ReadAllText(Path.Combine(outputDir, "Demo.Orders.OrdersRules.html"));
            string billingTypeHtml = File.ReadAllText(Path.Combine(outputDir, "Demo.Billing.BillingRules.html"));
            Assert.Contains("href=\"spec-orders-rules.html\"", ordersTypeHtml, StringComparison.Ordinal);
            Assert.Contains("href=\"spec-billing-rules.html\"", billingTypeHtml, StringComparison.Ordinal);

            // Non-generic Result is NOT overwritten by Result<T> in <see cref="Result"/> linking; overloads get distinct IDs.
            string genericResultHtml = File.ReadAllText(Path.Combine(outputDir, "Demo.Result_T_.html"));
            Assert.Contains("href=\"Demo.Result.html\"", genericResultHtml, StringComparison.Ordinal);
            Assert.Contains("id=\"m-load\"", genericResultHtml, StringComparison.Ordinal);
            Assert.Contains("id=\"m-load-2\"", genericResultHtml, StringComparison.Ordinal);
            Assert.Contains("Generic result wrapping Result and true.", genericResultHtml, StringComparison.Ordinal);

            // Private/internal interface members excluded.
            string ifaceHtml = File.ReadAllText(Path.Combine(outputDir, "Demo.IService.html"));
            Assert.Contains("Execute", ifaceHtml, StringComparison.Ordinal);
            Assert.DoesNotContain("SecretHelper", ifaceHtml, StringComparison.Ordinal);
            Assert.DoesNotContain("InternalHelper", ifaceHtml, StringComparison.Ordinal);

            // Mermaid directive stripped & strict security + theme-change handler emitted.
            string ordersSpecHtml = File.ReadAllText(Path.Combine(outputDir, "spec-orders-rules.html"));
            Assert.DoesNotContain("%%{init", ordersSpecHtml, StringComparison.Ordinal);
            Assert.Contains("securityLevel: 'strict'", ordersSpecHtml, StringComparison.Ordinal);
            Assert.Contains("floorplan-theme-change", ordersSpecHtml, StringComparison.Ordinal);

            // Offline JS search index file generated & SAFE_URL_RE present.
            Assert.Contains(Directory.GetFiles(outputDir, "search-index.*.js"), static _ => true);
            string searchJs = File.ReadAllText(Path.Combine(outputDir, $"search.{DocAssets.ScriptHash}.js"));
            Assert.Contains("SAFE_URL_RE", searchJs, StringComparison.Ordinal);

            // Reject disallowed --logo extension (.html), empty target path, and file-at-output!
            string badLogo = Path.Combine(root, "evil.html");
            File.WriteAllText(badLogo, "<script>alert(1)</script>");
            using (var o = new StringWriter())
            using (var e = new StringWriter())
            {
                Assert.Equal(2, await Program.RunAsync(["doc", root, "--logo", badLogo], o, e));
                Assert.Contains("Unsupported logo image extension", e.ToString(), StringComparison.Ordinal);
            }

            using (var o = new StringWriter())
            using (var e = new StringWriter())
            {
                Assert.Equal(2, await Program.RunAsync(["doc", ""], o, e));
            }

            using (var o = new StringWriter())
            using (var e = new StringWriter())
            {
                Assert.Equal(1, await Program.RunAsync(["doc", root, "--output", badLogo], o, e));
                Assert.Contains("Failed to generate documentation", e.ToString(), StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string FindRepoRoot()
    {
        string? cur = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(cur))
        {
            if (File.Exists(Path.Combine(cur, "Floorplan.slnx")))
            {
                return cur;
            }

            cur = Path.GetDirectoryName(cur);
        }

        throw new InvalidOperationException("Could not locate Floorplan.slnx repository root.");
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"floorplan-doc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
