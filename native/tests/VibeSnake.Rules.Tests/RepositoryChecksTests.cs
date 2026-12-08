using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using RepositoryChecks;

namespace VibeSnake.Rules.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ExternalProcessIntegrationGroup
{
    public const string Name = "External process integration";
}

[Collection(ExternalProcessIntegrationGroup.Name)]
public sealed class RepositoryChecksTests
{
    private static readonly int[] EmojiPolicyCodePoints =
        [0x1F1E6, 0x1F300, 0x1FAFF, 0x200D, 0x20E3, 0xFE0F];

    public static TheoryData<string, string> CanonicalVersionMappings => new()
    {
        { "0.3.0-alpha.1", "0.3.0a1" },
        { "1.2.3-beta.4", "1.2.3b4" },
        { "2.0.0-rc.5", "2.0.0rc5" },
        { "1.0.0", "1.0.0" },
    };

    public static TheoryData<string> InvalidCanonicalVersions => new()
    {
        "01.0.0",
        "1.0",
        "1.0.0-alpha.0",
        "1.0.0-preview.1",
        "1.0.0+local",
        "../1.0.0",
    };

    public static TheoryData<string> InvalidVersionFiles => new()
    {
        "0.3.0a1\n",
        " 0.3.0-alpha.1\n",
        "0.3.0-alpha.1 \n",
        "0.3.0-alpha.1\n\n",
        "0.3.0-alpha.1\r\n",
        "0.3.0-alpha.1",
    };

    [Theory]
    [MemberData(nameof(CanonicalVersionMappings))]
    public void Canonical_product_versions_map_to_package_versions(
        string productVersion,
        string packageVersion)
    {
        Assert.Equal(packageVersion, ProductVersionCheck.MapPackageVersion(productVersion));
    }

    [Theory]
    [MemberData(nameof(InvalidCanonicalVersions))]
    public void Noncanonical_product_versions_are_rejected(string version)
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => ProductVersionCheck.MapPackageVersion(version));

        Assert.Contains("Unsupported canonical product version", exception.Message);
    }

    [Theory]
    [MemberData(nameof(InvalidVersionFiles))]
    public void Version_file_requires_one_canonical_lf_terminated_line(string source)
    {
        WithTemporaryDirectory(root =>
        {
            File.WriteAllText(
                Path.Combine(root, "VERSION"),
                source,
                new UTF8Encoding(false));

            Assert.Throws<InvalidDataException>(() => ProductVersionCheck.ReadCanonicalVersion(root));
        });
    }

    [Fact]
    public void Version_file_rejects_invalid_utf8()
    {
        WithTemporaryDirectory(root =>
        {
            File.WriteAllBytes(Path.Combine(root, "VERSION"), [0xff, 0x0a]);

            var exception = Assert.Throws<InvalidDataException>(
                () => ProductVersionCheck.ReadCanonicalVersion(root));
            Assert.Contains("valid UTF-8", exception.Message);
        });
    }

    [Fact]
    public void Aligned_repository_versions_pass()
    {
        WithTemporaryDirectory(root =>
        {
            WriteVersionFixture(root);

            var result = ProductVersionCheck.Inspect(root);

            Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
            Assert.Equal(
                "Product versions aligned: product=0.3.0-alpha.1 package=0.3.0a1",
                result.SuccessMessage);
        });
    }

    [Fact]
    public void Duplicate_or_drifted_version_declarations_fail_closed()
    {
        WithTemporaryDirectory(root =>
        {
            WriteVersionFixture(root);
            File.AppendAllText(
                Path.Combine(root, "pyproject.toml"),
                "version = \"0.3.0a1\"\n",
                new UTF8Encoding(false));

            var duplicate = ProductVersionCheck.Inspect(root);

            Assert.False(duplicate.Passed);
            Assert.Contains(duplicate.Failures, failure => failure.Contains(
                "found 2",
                StringComparison.Ordinal));

            WriteVersionFixture(root);
            File.WriteAllText(
                Path.Combine(root, "game", "scripts", "ProductIdentity.cs"),
                "public const string AppVersion = \"0.3.1\";\n",
                new UTF8Encoding(false));

            var drift = ProductVersionCheck.Inspect(root);

            Assert.False(drift.Passed);
            Assert.Contains(drift.Failures, failure => failure.StartsWith(
                "Product version mismatch:",
                StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Version_inspection_reports_missing_or_invalid_canonical_version()
    {
        WithTemporaryDirectory(root =>
        {
            var missing = ProductVersionCheck.Inspect(root);

            Assert.False(missing.Passed);
            Assert.Contains(
                "Could not read canonical product version from VERSION.",
                missing.Failures);

            File.WriteAllText(
                Path.Combine(root, "VERSION"),
                "not-semver\n",
                new UTF8Encoding(false));

            var malformed = ProductVersionCheck.Inspect(root);

            Assert.False(malformed.Passed);
            Assert.Contains(malformed.Failures, failure => failure.Contains(
                "canonical stable or prerelease SemVer",
                StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Version_inspection_reports_missing_and_non_utf8_declarations()
    {
        WithTemporaryDirectory(root =>
        {
            WriteVersionFixture(root);
            File.Delete(Path.Combine(root, "src", "vibesnake", "__init__.py"));
            File.WriteAllBytes(Path.Combine(root, "pyproject.toml"), [0xff]);

            var result = ProductVersionCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Contains("Could not read pyproject.toml as UTF-8 text.", result.Failures);
            Assert.Contains(result.Failures, failure => failure.StartsWith(
                "Could not read src",
                StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Documentation_check_accepts_local_external_encoded_and_fenced_links()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDocumentationFixture(root);
            File.WriteAllText(
                Path.Combine(root, "docs", "guide.md"),
                "[root](../README.md)\n"
                + "[encoded](<space%20name.md>)\n"
                + "[section](#local)\n"
                + "[web](https://example.test/missing)\n"
                + "[network](ftp://example.test/missing)\n"
                + "[mail](mailto:test@example.test)\n"
                + "```text\n[ignored](missing.md)\n```\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(root, "docs", "space name.md"),
                "# Encoded\n",
                new UTF8Encoding(false));

            var result = DocumentationCheck.Inspect(root);

            Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
        });
    }

    [Fact]
    public void Documentation_check_reports_missing_targets_with_stable_locations()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDocumentationFixture(root);
            File.WriteAllText(
                Path.Combine(root, "docs", "guide.md"),
                "# Guide\n\n[missing](nowhere.md)\n",
                new UTF8Encoding(false));

            var result = DocumentationCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Contains(
                "docs/guide.md:3: missing target nowhere.md",
                result.Failures);
        });
    }

    [Fact]
    public void Documentation_check_handles_root_query_empty_and_protocol_relative_targets()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDocumentationFixture(root);
            WriteFile(
                root,
                "docs/guide.md",
                "[root](/README.md?view=1#top)\n"
                + "[empty](#section)\n"
                + "[query](?mode=local)\n"
                + "[protocol](//example.test/file.md)\n");

            var result = DocumentationCheck.Inspect(root);

            Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
        });
    }

    [Fact]
    public void Documentation_check_reports_invalid_local_targets_and_utf8()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDocumentationFixture(root);
            WriteFile(root, "docs/guide.md", "[invalid](bad%00path.md)\n");

            var invalidTarget = DocumentationCheck.Inspect(root);

            Assert.False(invalidTarget.Passed);
            Assert.Contains(invalidTarget.Failures, failure => failure.Contains(
                "invalid target bad%00path.md",
                StringComparison.Ordinal));

            File.WriteAllBytes(Path.Combine(root, "docs", "guide.md"), [0xff]);

            var invalidText = DocumentationCheck.Inspect(root);

            Assert.False(invalidText.Passed);
            Assert.Contains(invalidText.Failures, failure => failure.Contains(
                "could not read UTF-8 text",
                StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Documentation_check_rejects_duplicate_contract_and_resource_claims()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDocumentationFixture(root);
            File.WriteAllText(
                Path.Combine(root, "CHANGELOG.md"),
                "contracts to `1.2.3` with rules resource v4\n"
                + "contracts to `1.2.3` with rules resource v4\n",
                new UTF8Encoding(false));

            var result = DocumentationCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Contains(result.Failures, failure => failure.Contains(
                "agent contract version 1.2.3 is already claimed on line 1",
                StringComparison.Ordinal));
            Assert.Contains(result.Failures, failure => failure.Contains(
                "rules resource v4 is already claimed on line 1",
                StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Documentation_check_requires_every_canonical_document()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDocumentationFixture(root);
            File.Delete(Path.Combine(root, "SUPPORT.md"));

            var result = DocumentationCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Contains("missing canonical document: SUPPORT.md", result.Failures);
        });
    }

    [Fact]
    public void Documentation_check_reports_missing_tree_and_unreadable_changelog()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDocumentationFixture(root);
            Directory.Delete(Path.Combine(root, "docs"), true);

            var missingTree = DocumentationCheck.Inspect(root);

            Assert.False(missingTree.Passed);
            Assert.Contains("missing canonical document tree: docs", missingTree.Failures);

            WriteDocumentationFixture(root);
            File.WriteAllBytes(Path.Combine(root, "CHANGELOG.md"), [0xff]);

            var invalidChangelog = DocumentationCheck.Inspect(root);

            Assert.False(invalidChangelog.Passed);
            Assert.Contains(
                "CHANGELOG.md: could not read UTF-8 text.",
                invalidChangelog.Failures);
        });
    }

    [Fact]
    public void Documentation_check_reports_a_missing_changelog_contract_source()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDocumentationFixture(root);
            File.Delete(Path.Combine(root, "CHANGELOG.md"));

            var result = DocumentationCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Contains("missing CHANGELOG.md", result.Failures);
        });
    }

    [Fact]
    public void Source_policy_files_match_the_active_authored_scope()
    {
        WithTemporaryDirectory(root =>
        {
            WriteFile(root, "README.md", "# Root\n");
            WriteFile(root, "assets/README.md", "# Assets\n");
            WriteFile(root, "src/active.PY", "value = 1\n");
            WriteFile(root, "docs/guide.md", "# Guide\n");
            WriteFile(root, "docs/archive/history.md", "# History\n");
            WriteFile(root, "docs/research/notes.md", "# Notes\n");
            WriteFile(root, "native/obj/generated.cs", "class Generated {}\n");
            WriteFile(root, "config/not-in-scan.yaml", "value: 1\n");

            var files = SourcePolicyCheck.PolicyFiles(root);

            Assert.Equal(
                ["README.md", "assets/README.md", "docs/guide.md", "src/active.PY"],
                files);
        });
    }

    [Fact]
    public void Source_policy_reports_text_unicode_marker_and_attribution_rules()
    {
        WithTemporaryDirectory(root =>
        {
            var marker = string.Concat("to", "do");
            var assistantName = string.Concat("co", "dex");
            var emDash = char.ConvertFromUtf32(0x2014);
            var emoji = char.ConvertFromUtf32(0x1F40D);
            WriteFile(
                root,
                "src/bad.cs",
                $"// {marker}: later\nvar separator = \"{emDash}\";\nvar icon = \"{emoji}\";\n// generated by {assistantName}\n");

            var result = SourcePolicyCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Equal(
                [
                    "src/bad.cs:1: unfinished-work marker is forbidden",
                    "src/bad.cs:2: em dash is forbidden",
                    "src/bad.cs:3: emoji is forbidden",
                    "src/bad.cs:4: assistant attribution is forbidden",
                ],
                result.Failures);
        });
    }

    [Fact]
    public void Source_policy_allows_markers_only_in_the_canonical_standard()
    {
        WithTemporaryDirectory(root =>
        {
            var marker = string.Concat("FIX", "ME");
            WriteFile(
                root,
                "docs/engineering/CODE_QUALITY_STANDARDS.md",
                $"The forbidden example is {marker}.\n");
            WriteFile(root, "src/active.cs", "class Active {}\n");

            var result = SourcePolicyCheck.Inspect(root);

            Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
        });
    }

    [Fact]
    public void Source_policy_covers_every_declared_emoji_range()
    {
        WithTemporaryDirectory(root =>
        {
            WriteFile(
                root,
                "docs/emoji.md",
                string.Join('\n', EmojiPolicyCodePoints.Select(char.ConvertFromUtf32)) + "\n");

            var result = SourcePolicyCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Equal(6, result.Failures.Count);
            Assert.All(result.Failures, failure => Assert.EndsWith("emoji is forbidden", failure));
        });
    }

    [Fact]
    public void Source_policy_rejects_credentials_across_the_repository()
    {
        WithTemporaryDirectory(root =>
        {
            string[] forbiddenPaths =
            [
                ".env",
                "config/.env.production",
                "signing/id_rsa",
                "signing/id_rsa.pub",
                "signing/AuthKey_RELEASE.P8",
                "signing/release.keystore",
                "outside/windows.PFX",
                "outside/signing.key",
            ];
            foreach (var relativePath in forbiddenPaths)
            {
                WriteFile(root, relativePath, "private\n");
            }

            WriteFile(root, ".git/ignored.pem", "private\n");
            WriteFile(root, "build/ignored.p12", "private\n");

            var result = SourcePolicyCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Equal(forbiddenPaths.Length, result.Failures.Count);
            Assert.Equal(
                forbiddenPaths.Order(StringComparer.Ordinal),
                result.Failures.Select(failure => failure.Split(':', 2)[0]));
            Assert.All(
                result.Failures,
                failure => Assert.EndsWith("credential or signing material is forbidden", failure));
        });
    }

    [Fact]
    public void Source_policy_reports_unreadable_utf8_deterministically()
    {
        WithTemporaryDirectory(root =>
        {
            var path = Path.Combine(root, "src", "invalid.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, [0xC3, 0x28]);

            var result = SourcePolicyCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Single(result.Failures);
            Assert.StartsWith("src/invalid.cs:1: unreadable UTF-8 text:", result.Failures[0]);
            Assert.DoesNotContain('\n', result.Failures[0]);
            Assert.DoesNotContain('\r', result.Failures[0]);
        });
    }

    [Fact]
    public void Source_policy_reports_python_placeholders_at_stable_lines()
    {
        WithTemporaryDirectory(root =>
        {
            WriteFile(
                root,
                "src/bad.py",
                "def empty():\n"
                + "    pass\n"
                + "assert ((True)), 'message'\n"
                + "try:\n"
                + "    value = 1\n"
                + "except:\n"
                + "    value = 2\n"
                + "...\n"
                + "def inline(): ...\n"
                + "value = 1; ...\n");

            var result = SourcePolicyCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Equal(
                [
                    "src/bad.py:2: empty pass statement is forbidden",
                    "src/bad.py:3: constant-true assertion is forbidden",
                    "src/bad.py:6: bare except clause is forbidden",
                    "src/bad.py:8: ellipsis placeholder is forbidden",
                    "src/bad.py:9: ellipsis placeholder is forbidden",
                    "src/bad.py:10: ellipsis placeholder is forbidden",
                ],
                result.Failures);
        });
    }

    [Fact]
    public void Source_policy_ignores_python_tokens_in_strings_comments_and_values()
    {
        WithTemporaryDirectory(root =>
        {
            WriteFile(
                root,
                "src/valid.py",
                "text = '''pass assert True except: ...'''\n"
                + "# pass assert True except: ...\n"
                + "sentinel = ...\n"
                + "items = [...]\n"
                + "assert value is True\n"
                + "try:\n"
                + "    value = 1\n"
                + "except ValueError:\n"
                + "    value = 2\n"
                + "def complete(): return Ellipsis\n");

            var result = SourcePolicyCheck.Inspect(root);

            Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
        });
    }

    [Fact]
    public void Source_policy_handles_multiline_and_deduplicated_python_statements()
    {
        WithTemporaryDirectory(root =>
        {
            WriteFile(
                root,
                "src/placeholders.py",
                "def multiline():\n"
                + "    (\n"
                + "        ...\n"
                + "    )\n"
                + "pass; pass\n");

            var result = SourcePolicyCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Equal(
                [
                    "src/placeholders.py:3: ellipsis placeholder is forbidden",
                    "src/placeholders.py:5: empty pass statement is forbidden",
                ],
                result.Failures);
        });
    }

    [Theory]
    [InlineData("value = 'unterminated\n", 1, "unterminated string literal")]
    [InlineData("value = (1]\n", 1, "unbalanced delimiters")]
    [InlineData("value = [1\n", 1, "unbalanced delimiters")]
    public void Source_policy_rejects_invalid_python_lexical_structure(
        string source,
        int line,
        string detail)
    {
        WithTemporaryDirectory(root =>
        {
            WriteFile(root, "src/invalid.py", source);

            var result = SourcePolicyCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Equal(
                $"src/invalid.py:{line}: invalid Python lexical structure: {detail}",
                Assert.Single(result.Failures));
        });
    }

    [Fact]
    public void Source_policy_rejects_a_missing_repository_root()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        var result = SourcePolicyCheck.Inspect(missing);

        Assert.False(result.Passed);
        Assert.Equal("repository root does not exist", Assert.Single(result.Failures));
    }

    [Fact]
    public void Candidate_freeze_policy_resolves_direct_nested_overlapping_and_generated_surfaces()
    {
        WithTemporaryDirectory(root =>
        {
            WriteCandidateFreezeFixture(root);

            var result = CandidateFreezeCheck.Inspect(root);

            Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
            Assert.Contains("7 frozen-surface files (pre-freeze)", result.SuccessMessage);
        });
    }

    [Fact]
    public void Candidate_freeze_policy_fails_closed_for_missing_invalid_utf8_and_malformed_json()
    {
        WithTemporaryDirectory(root =>
        {
            var missing = CandidateFreezeCheck.Inspect(root);
            Assert.False(missing.Passed);
            Assert.Contains(missing.Failures, failure => failure.Contains(
                "candidate freeze policy is unreadable",
                StringComparison.Ordinal));

            var policyPath = Path.Combine(root, "config", "candidate_freeze_policy_v1.json");
            Directory.CreateDirectory(Path.GetDirectoryName(policyPath)!);
            File.WriteAllBytes(policyPath, [0xff]);
            var invalidUtf8 = CandidateFreezeCheck.Inspect(root);
            Assert.False(invalidUtf8.Passed);
            Assert.Contains(invalidUtf8.Failures, failure => failure.Contains(
                "candidate freeze policy is unreadable",
                StringComparison.Ordinal));

            File.WriteAllText(policyPath, "{", new UTF8Encoding(false));
            var malformed = CandidateFreezeCheck.Inspect(root);
            Assert.False(malformed.Passed);
            Assert.Contains(malformed.Failures, failure => failure.Contains(
                "candidate freeze policy is unreadable",
                StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Candidate_freeze_policy_rejects_unknown_missing_duplicate_and_wrong_type_fields()
    {
        WithTemporaryDirectory(root =>
        {
            WriteCandidateFreezeFixture(root);
            var policy = ReadCandidateFreezePolicy(root);
            policy["unexpected"] = true;
            WriteCandidateFreezePolicy(root, policy);
            Assert.False(CandidateFreezeCheck.Inspect(root).Passed);

            WriteCandidateFreezeFixture(root);
            policy = ReadCandidateFreezePolicy(root);
            policy.Remove("policyId");
            WriteCandidateFreezePolicy(root, policy);
            Assert.False(CandidateFreezeCheck.Inspect(root).Passed);

            WriteCandidateFreezeFixture(root);
            var policyPath = Path.Combine(root, "config", "candidate_freeze_policy_v1.json");
            var duplicate = File.ReadAllText(policyPath, Encoding.UTF8)
                .Replace("\"schemaVersion\": 1,", "\"schemaVersion\": 1,\n  \"schemaVersion\": 1,", StringComparison.Ordinal);
            File.WriteAllText(policyPath, duplicate, new UTF8Encoding(false));
            var duplicateResult = CandidateFreezeCheck.Inspect(root);
            Assert.False(duplicateResult.Passed);
            Assert.Contains(duplicateResult.Failures, failure => failure.Contains(
                "duplicate object field",
                StringComparison.Ordinal));

            WriteCandidateFreezeFixture(root);
            policy = ReadCandidateFreezePolicy(root);
            policy["schemaVersion"] = "1";
            WriteCandidateFreezePolicy(root, policy);
            Assert.False(CandidateFreezeCheck.Inspect(root).Passed);
        });
    }

    [Fact]
    public void Candidate_freeze_policy_rejects_unsafe_empty_and_broadened_contracts()
    {
        WithTemporaryDirectory(root =>
        {
            WriteCandidateFreezeFixture(root);
            var policy = ReadCandidateFreezePolicy(root);
            var contracts = policy["frozenContracts"]!.AsArray();
            contracts[0]!["pathPatterns"] = JsonStrings("../outside/**/*.cs");
            WriteCandidateFreezePolicy(root, policy);

            var unsafeResult = CandidateFreezeCheck.Inspect(root);

            Assert.False(unsafeResult.Passed);
            Assert.Contains(unsafeResult.Failures, failure => failure.Contains(
                "unsafe path pattern",
                StringComparison.Ordinal));
            Assert.Contains(unsafeResult.Failures, failure => failure.Contains(
                "resolved to no files",
                StringComparison.Ordinal));

            WriteCandidateFreezeFixture(root);
            policy = ReadCandidateFreezePolicy(root);
            contracts = policy["frozenContracts"]!.AsArray();
            contracts[0]!["pathPatterns"] = JsonStrings("surface/missing/**/*.cs");
            WriteCandidateFreezePolicy(root, policy);
            var missingResult = CandidateFreezeCheck.Inspect(root);
            Assert.False(missingResult.Passed);
            Assert.Contains(missingResult.Failures, failure => failure.Contains(
                "matched no files",
                StringComparison.Ordinal));

            WriteCandidateFreezeFixture(root);
            policy = ReadCandidateFreezePolicy(root);
            contracts = policy["frozenContracts"]!.AsArray();
            var firstContract = contracts[0]!.DeepClone();
            var secondContract = contracts[1]!.DeepClone();
            contracts[0] = secondContract;
            contracts[1] = firstContract;
            WriteCandidateFreezePolicy(root, policy);
            Assert.Contains(
                CandidateFreezeCheck.Inspect(root).Failures,
                failure => failure.Contains("frozenContracts IDs", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Candidate_freeze_policy_rejects_prerequisite_change_and_severity_drift()
    {
        WithTemporaryDirectory(root =>
        {
            WriteCandidateFreezeFixture(root);
            var policy = ReadCandidateFreezePolicy(root);
            policy["allowedChangeKinds"]!.AsArray().Add("feature");
            policy["requiredChangeEvidence"]!.AsArray().RemoveAt(0);
            policy["prerequisiteGates"]![0]!["state"] = "unknown";
            policy["severityPolicy"]![3]!["releaseEffect"] = "always-blocks";
            WriteCandidateFreezePolicy(root, policy);

            var result = CandidateFreezeCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Contains(result.Failures, failure => failure.StartsWith(
                "allowedChangeKinds",
                StringComparison.Ordinal));
            Assert.Contains(result.Failures, failure => failure.StartsWith(
                "requiredChangeEvidence",
                StringComparison.Ordinal));
            Assert.Contains(result.Failures, failure => failure.Contains(
                "must be 'open' or 'passed'",
                StringComparison.Ordinal));
            Assert.Contains(result.Failures, failure => failure.StartsWith(
                "severityPolicy",
                StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Candidate_freeze_policy_rejects_activation_before_freeze()
    {
        WithTemporaryDirectory(root =>
        {
            WriteCandidateFreezeFixture(
                root,
                activation: CandidateActivation("a".PadLeft(40, 'a'), "2026-08-21T12:00:00Z", "b".PadLeft(64, 'b')));

            var result = CandidateFreezeCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Contains("pre-freeze activation fields must all be null", result.Failures);
        });
    }

    [Fact]
    public void Candidate_freeze_baseline_requires_exact_identity_and_closed_prerequisites()
    {
        WithTemporaryDirectory(root =>
        {
            WriteCandidateFreezeFixture(root);
            Assert.Throws<InvalidDataException>(() =>
                CandidateFreezeCheck.BuildBaselineJson(
                    root,
                    "a".PadLeft(40, 'a'),
                    "2026-08-21T12:00:00Z"));

            WriteCandidateFreezeFixture(root, prerequisitesPassed: true);
            Assert.Throws<InvalidDataException>(() =>
                CandidateFreezeCheck.BuildBaselineJson(root, "main", "2026-08-21T12:00:00Z"));
            Assert.Throws<InvalidDataException>(() =>
                CandidateFreezeCheck.BuildBaselineJson(root, "a".PadLeft(40, 'a'), "today"));
            Assert.Throws<InvalidDataException>(() =>
                CandidateFreezeCheck.BuildBaselineJson(
                    root,
                    "a".PadLeft(40, 'a'),
                    "2026-99-99T12:00:00Z"));
        });
    }

    [Fact]
    public void Candidate_freeze_baseline_is_deterministic_sorted_and_complete()
    {
        WithTemporaryDirectory(root =>
        {
            WriteCandidateFreezeFixture(root, prerequisitesPassed: true);
            var revision = "a".PadLeft(40, 'a');
            const string generatedUtc = "2026-08-21T12:00:00Z";

            var first = CandidateFreezeCheck.BuildBaselineJson(root, revision, generatedUtc);
            var second = CandidateFreezeCheck.BuildBaselineJson(root, revision, generatedUtc);

            Assert.Equal(first, second);
            var baseline = JsonNode.Parse(first)!.AsObject();
            var files = baseline["files"]!.AsArray();
            Assert.Equal(7, files.Count);
            var paths = files.Select(file => file!["path"]!.GetValue<string>()).ToArray();
            Assert.Equal(paths.Order(StringComparer.Ordinal), paths);
            Assert.DoesNotContain(paths, path => path.Contains("/obj/", StringComparison.Ordinal));
            var replay = files.Single(file =>
                file!["path"]!.GetValue<string>() == "surface/rules/ReplayContracts.cs")!;
            Assert.Equal(
                ["replay-schema", "rules"],
                replay["contractIds"]!.AsArray().Select(value => value!.GetValue<string>()));
            Assert.Matches("^[0-9a-f]{64}$", baseline["combinedSha256"]!.GetValue<string>());
        });
    }

    [Fact]
    public void Candidate_freeze_frozen_policy_accepts_exact_baseline_and_rejects_source_drift()
    {
        WithTemporaryDirectory(root =>
        {
            ActivateCandidateFreeze(root);

            var exact = CandidateFreezeCheck.Inspect(root);

            Assert.True(exact.Passed, string.Join(Environment.NewLine, exact.Failures));
            WriteFile(root, "surface/rules/Direct.cs", "changed\n");
            var drift = CandidateFreezeCheck.Inspect(root);
            Assert.False(drift.Passed);
            Assert.Contains(
                "frozen contract files differ from the baseline manifest",
                drift.Failures);
            Assert.Contains(
                "baseline combined SHA-256 does not match current frozen contracts",
                drift.Failures);
        });
    }

    [Fact]
    public void Candidate_freeze_frozen_policy_rejects_manifest_hash_and_shape_drift()
    {
        WithTemporaryDirectory(root =>
        {
            ActivateCandidateFreeze(root);
            var manifestPath = Path.Combine(root, "config", "candidate_freeze_baseline_v1.json");
            File.AppendAllText(manifestPath, "\n", new UTF8Encoding(false));

            var hashDrift = CandidateFreezeCheck.Inspect(root);

            Assert.False(hashDrift.Passed);
            Assert.Contains(
                "baseline manifest SHA-256 does not match the activation record",
                hashDrift.Failures);

            ActivateCandidateFreeze(root);
            var manifest = JsonNode.Parse(File.ReadAllText(manifestPath, Encoding.UTF8))!.AsObject();
            manifest["unexpected"] = true;
            WriteFile(root, "config/candidate_freeze_baseline_v1.json", RenderJson(manifest));
            UpdateCandidateBaselineHash(root);
            var shapeDrift = CandidateFreezeCheck.Inspect(root);
            Assert.False(shapeDrift.Passed);
            Assert.Contains(shapeDrift.Failures, failure => failure.Contains(
                "baseline manifest is unreadable",
                StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Candidate_freeze_frozen_policy_rejects_open_or_ambiguous_activation()
    {
        WithTemporaryDirectory(root =>
        {
            WriteCandidateFreezeFixture(
                root,
                state: "frozen",
                activation: CandidateActivation("MAIN", "today", "not-a-hash"));

            var result = CandidateFreezeCheck.Inspect(root);

            Assert.False(result.Passed);
            Assert.Contains(
                "every prerequisite gate must pass before the policy is frozen",
                result.Failures);
            Assert.Contains(result.Failures, failure => failure.StartsWith(
                "candidateRevision",
                StringComparison.Ordinal));
            Assert.Contains(result.Failures, failure => failure.StartsWith(
                "activatedUtc",
                StringComparison.Ordinal));
            Assert.Contains(result.Failures, failure => failure.StartsWith(
                "baselineSha256",
                StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Candidate_freeze_baseline_command_writes_atomically_and_reports_failures()
    {
        WithTemporaryDirectory(root =>
        {
            WriteCandidateFreezeFixture(root, prerequisitesPassed: true);
            var output = new StringWriter();
            var error = new StringWriter();
            var revision = "a".PadLeft(40, 'a');

            var code = RepositoryCheckCommand.Run(
                [
                    "freeze-baseline",
                    revision,
                    "2026-08-21T12:00:00Z",
                    root,
                    "config/custom_freeze_baseline.json",
                ],
                output,
                error);

            Assert.Equal(0, code);
            Assert.Equal(string.Empty, error.ToString());
            Assert.Contains("with 7 files", output.ToString());
            Assert.True(File.Exists(Path.Combine(root, "config", "custom_freeze_baseline.json")));
            Assert.Empty(Directory.EnumerateFiles(
                Path.Combine(root, "config"),
                ".custom_freeze_baseline.json.*.tmp"));

            WriteCandidateFreezeFixture(root);
            output = new StringWriter();
            error = new StringWriter();
            code = RepositoryCheckCommand.Run(
                ["freeze-baseline", revision, "2026-08-21T12:00:00Z", root],
                output,
                error);
            Assert.Equal(1, code);
            Assert.Equal(string.Empty, output.ToString());
            Assert.Contains("prerequisite gate must pass", error.ToString());
        });
    }

    [Fact]
    public void Dependency_lock_digest_is_path_content_order_sensitive_and_contained()
    {
        WithTemporaryDirectory(root =>
        {
            WriteFile(root, "requirements.txt", "runtime>=1\n");
            WriteFile(root, "requirements-dev.txt", "-r requirements.txt\ntest>=2\n");
            List<string> inputs = ["requirements.txt", "requirements-dev.txt"];

            var original = DependencyLockCheck.ComputeInputDigest(root, inputs);
            WriteFile(root, "requirements-dev.txt", "-r requirements.txt\ntest>=3\n");

            Assert.NotEqual(original, DependencyLockCheck.ComputeInputDigest(root, inputs));
            Assert.NotEqual(
                original,
                DependencyLockCheck.ComputeInputDigest(root, inputs.AsEnumerable().Reverse().ToArray()));
            Assert.Throws<InvalidDataException>(
                () => DependencyLockCheck.ComputeInputDigest(root, ["../outside.txt"]));
            Assert.Throws<InvalidDataException>(
                () => DependencyLockCheck.ComputeInputDigest(root, ["missing.txt"]));
            Assert.Throws<InvalidDataException>(
                () => DependencyLockCheck.ComputeInputDigest(root, [Path.GetFullPath("absolute.txt")]));
        });
    }

    [Fact]
    public void Dependency_lock_validation_requires_current_lf_pinned_hashed_content()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDependencyLockInputs(root);
            var valid = RenderDependencyLock(root, "ci");

            Assert.Equal(2, DependencyLockCheck.ValidateLockText(valid, root));

            var failures = new (string Source, string Message)[]
            {
                (valid.TrimEnd('\n'), "end with a newline"),
                (valid.Replace("\n", "\r\n", StringComparison.Ordinal), "LF line endings"),
                (valid.Replace("# Generator: RepositoryChecks", "# Generator: unknown", StringComparison.Ordinal), "generator header"),
                (Regex.Replace(valid, "# Inputs-SHA256: [a-f0-9]{64}", "# Inputs-SHA256: " + new string('0', 64)), "stale"),
                (valid.Replace("runtime==1.2.3", "runtime>=1.2.3", StringComparison.Ordinal), "exactly pinned"),
                (valid.Replace("    --hash=sha256:" + new string('a', 64) + "\n", string.Empty, StringComparison.Ordinal), "no SHA-256 hash"),
                (valid.Replace(new string('a', 64), new string('A', 64), StringComparison.Ordinal), "no SHA-256 hash"),
            };
            foreach (var (source, message) in failures)
            {
                var exception = Assert.Throws<InvalidDataException>(
                    () => DependencyLockCheck.ValidateLockText(source, root));
                Assert.Contains(message, exception.Message, StringComparison.Ordinal);
            }

            var headerOnly = valid[..valid.IndexOf("runtime==", StringComparison.Ordinal)];
            var empty = Assert.Throws<InvalidDataException>(
                () => DependencyLockCheck.ValidateLockText(headerOnly, root));
            Assert.Contains("no requirements", empty.Message, StringComparison.Ordinal);
            Assert.Throws<InvalidDataException>(
                () => DependencyLockCheck.ValidateLockText(valid, root, "unknown"));
        });
    }

    [Fact]
    public void Dependency_lock_rendering_removes_uv_header_and_normalizes_crlf()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDependencyLockInputs(root);
            var digest = DependencyLockCheck.ComputeInputDigest(
                root,
                ["pyproject.toml", "requirements.txt", "requirements-dev.txt"]);
            var raw = "# uv header\r\n\r\nruntime==1.2.3 \\\r\n"
                + $"    --hash=sha256:{new string('a', 64)}\r\n";

            var rendered = DependencyLockCheck.RenderGeneratedLock(raw, digest, "ci");

            Assert.DoesNotContain("uv header", rendered, StringComparison.Ordinal);
            Assert.DoesNotContain('\r', rendered);
            Assert.StartsWith("# Generator: RepositoryChecks\n", rendered, StringComparison.Ordinal);
            Assert.Equal(1, DependencyLockCheck.ValidateLockText(rendered, root));

            Assert.Throws<InvalidDataException>(
                () => DependencyLockCheck.RenderGeneratedLock("# comments only\n", digest, "ci"));
            Assert.Throws<InvalidDataException>(
                () => DependencyLockCheck.RenderGeneratedLock("package==1\rbroken\n", digest, "ci"));
        });
    }

    [Fact]
    public void Dependency_lock_inspection_reports_profiles_independently_and_strict_utf8()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDependencyLockFixture(root);

            var valid = DependencyLockCheck.Inspect(root);

            Assert.True(valid.Passed, string.Join(Environment.NewLine, valid.Failures));
            Assert.Equal(
                "Python dependency locks verified: ci packages=2, runtime packages=2",
                valid.SuccessMessage);

            File.WriteAllBytes(Path.Combine(root, "requirements-ci.lock"), [0xff]);
            File.Delete(Path.Combine(root, "requirements-runtime.lock"));
            var invalid = DependencyLockCheck.Inspect(root);
            Assert.False(invalid.Passed);
            Assert.Equal(2, invalid.Failures.Count);
            Assert.StartsWith("ci: dependency lock is unreadable", invalid.Failures[0], StringComparison.Ordinal);
            Assert.StartsWith("runtime: dependency lock is unreadable", invalid.Failures[1], StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Dependency_lock_generation_uses_exact_contract_and_atomic_replacement()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDependencyLockInputs(root);
            WriteFile(root, "requirements-ci.lock", "old\n");
            var resolver = new FakeDependencyResolverProcess();

            var count = DependencyLockCheck.WriteProfile(root, "ci", resolver);

            Assert.Equal(2, count);
            Assert.Equal(2, resolver.Calls.Count);
            Assert.Equal(["--version"], resolver.Calls[0].Arguments);
            Assert.Equal(TimeSpan.FromSeconds(10), resolver.Calls[0].Timeout);
            Assert.Equal(
                [
                    "pip",
                    "compile",
                    "requirements-dev.txt",
                    "--universal",
                    "--python-version",
                    "3.11",
                    "--generate-hashes",
                    "--output-file",
                ],
                resolver.Calls[1].Arguments[..^1]);
            Assert.Equal(TimeSpan.FromSeconds(180), resolver.Calls[1].Timeout);
            Assert.Equal(
                2,
                DependencyLockCheck.CheckProfile(root, "ci"));
            Assert.Empty(Directory.EnumerateFiles(root, ".requirements-ci.lock.*.tmp"));
        });
    }

    [Theory]
    [InlineData("wrong", 0, false, "uv 0.12.5\n", "is required")]
    [InlineData("missing", 0, false, "", "no version reported")]
    [InlineData("exit", 2, false, "uv 0.11.33\n", "unable to verify")]
    [InlineData("timeout", 0, true, "uv 0.11.33\n", "timed out after 10 seconds")]
    public void Dependency_lock_generation_rejects_unqualified_resolver_versions(
        string standardError,
        int exitCode,
        bool timedOut,
        string standardOutput,
        string expectedMessage)
    {
        WithTemporaryDirectory(root =>
        {
            WriteDependencyLockInputs(root);
            var resolver = new FakeDependencyResolverProcess
            {
                Results =
                {
                    new ResolverProcessResult(exitCode, standardOutput, standardError, timedOut),
                },
            };

            var exception = Assert.Throws<InvalidDataException>(
                () => DependencyLockCheck.WriteProfile(root, "ci", resolver));

            Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("warning: unstable", 0, false, "emitted a warning")]
    [InlineData("resolution failed", 2, false, "resolution failed")]
    [InlineData("", 0, true, "timed out after 180 seconds")]
    public void Dependency_lock_generation_rejects_resolution_failures(
        string standardError,
        int exitCode,
        bool timedOut,
        string expectedMessage)
    {
        WithTemporaryDirectory(root =>
        {
            WriteDependencyLockInputs(root);
            var resolver = new FakeDependencyResolverProcess
            {
                Results =
                {
                    new ResolverProcessResult(0, "uv 0.11.33\n", string.Empty),
                    new ResolverProcessResult(exitCode, string.Empty, standardError, timedOut),
                },
            };

            var exception = Assert.Throws<InvalidDataException>(
                () => DependencyLockCheck.WriteProfile(root, "runtime", resolver));

            Assert.Contains(expectedMessage, exception.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Dependency_lock_generation_reports_resolver_and_output_failures()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDependencyLockInputs(root);
            var missing = new FakeDependencyResolverProcess
            {
                ResolveException = new FileNotFoundException("resolver absent"),
            };
            Assert.Contains(
                "resolver absent",
                Assert.Throws<InvalidDataException>(
                    () => DependencyLockCheck.WriteProfile(root, "ci", missing)).Message,
                StringComparison.Ordinal);

            var launchFailure = new FakeDependencyResolverProcess
            {
                RunException = new IOException("launch failed"),
            };
            Assert.Contains(
                "unable to verify uv version",
                Assert.Throws<InvalidDataException>(
                    () => DependencyLockCheck.WriteProfile(root, "ci", launchFailure)).Message,
                StringComparison.Ordinal);

            var empty = new FakeDependencyResolverProcess { RawLock = "# comments only\n" };
            Assert.Contains(
                "empty dependency lock",
                Assert.Throws<InvalidDataException>(
                    () => DependencyLockCheck.WriteProfile(root, "ci", empty)).Message,
                StringComparison.Ordinal);

            var invalidUtf8 = new FakeDependencyResolverProcess { WriteInvalidUtf8 = true };
            Assert.Contains(
                "generated dependency lock is unreadable",
                Assert.Throws<InvalidDataException>(
                    () => DependencyLockCheck.WriteProfile(root, "ci", invalidUtf8)).Message,
                StringComparison.Ordinal);
        });
    }

    [Fact]
    public void System_dependency_resolver_prefers_checkout_then_path_and_fails_closed()
    {
        WithTemporaryDirectory(root =>
        {
            var localRelative = OperatingSystem.IsWindows()
                ? ".venv/Scripts/uv.exe"
                : ".venv/bin/uv";
            WriteFile(root, localRelative, string.Empty);
            var resolver = new SystemDependencyResolverProcess(string.Empty);

            Assert.Equal(
                Path.GetFullPath(Path.Combine(root, localRelative)),
                resolver.ResolveExecutable(root));

            File.Delete(Path.Combine(root, localRelative));
            var pathRoot = Path.Combine(root, "path");
            var executableName = OperatingSystem.IsWindows() ? "uv.exe" : "uv";
            WriteFile(root, "path/" + executableName, string.Empty);
            resolver = new SystemDependencyResolverProcess(pathRoot);
            Assert.Equal(
                Path.Combine(pathRoot, executableName),
                resolver.ResolveExecutable(root));
            resolver = new SystemDependencyResolverProcess(string.Empty);
            Assert.Throws<FileNotFoundException>(() => resolver.ResolveExecutable(root));
        });
    }

    [Fact]
    public void System_dependency_resolver_process_captures_output_exit_and_timeout()
    {
        var resolver = new SystemDependencyResolverProcess();
        string executable;
        string[] outputArguments;
        string[] timeoutArguments;
        if (OperatingSystem.IsWindows())
        {
            executable = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "cmd.exe");
            outputArguments = ["/D", "/S", "/C", "echo output & echo error 1>&2 & exit /b 7"];
            timeoutArguments = ["/D", "/S", "/C", "ping 127.0.0.1 -n 6 > nul"];
        }
        else
        {
            executable = "/bin/sh";
            outputArguments = ["-c", "printf output; printf error >&2; exit 7"];
            timeoutArguments = ["-c", "sleep 5"];
        }

        var completed = resolver.Run(
            executable,
            outputArguments,
            Directory.GetCurrentDirectory(),
            TimeSpan.FromSeconds(30));
        var timedOut = resolver.Run(
            executable,
            timeoutArguments,
            Directory.GetCurrentDirectory(),
            TimeSpan.FromMilliseconds(100));

        Assert.False(completed.TimedOut);
        Assert.Equal(7, completed.ExitCode);
        Assert.Contains("output", completed.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("error", completed.StandardError, StringComparison.Ordinal);
        Assert.True(timedOut.TimedOut);

        static string ReadBounded(string value)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(value));
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return BoundedProcessRunner
                .ReadBoundedAsync(reader, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
        }

        var exact = new string('x', BoundedProcessRunner.MaximumOutputCharacters);
        Assert.Equal(exact, ReadBounded(exact));
        var overflow = ReadBounded(exact + "overflow");
        Assert.Equal(BoundedProcessRunner.MaximumOutputCharacters, overflow.Length);
        Assert.EndsWith(
            BoundedProcessRunner.TruncatedOutputMarker,
            overflow,
            StringComparison.Ordinal);
        Assert.ThrowsAny<Exception>(() => resolver.Run(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
            [],
            Directory.GetCurrentDirectory(),
            TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void Dependency_lock_write_command_has_success_failure_and_usage_paths()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDependencyLockInputs(root);
            var output = new StringWriter();
            var error = new StringWriter();

            var success = RepositoryCheckCommand.Run(
                ["lock-write", "ci", root],
                output,
                error,
                new FakeDependencyResolverProcess());

            Assert.Equal(0, success);
            Assert.Equal(string.Empty, error.ToString());
            Assert.Contains("packages=2", output.ToString(), StringComparison.Ordinal);

            output = new StringWriter();
            error = new StringWriter();
            var failure = RepositoryCheckCommand.Run(
                ["lock-write", "runtime", root],
                output,
                error,
                new FakeDependencyResolverProcess { ResolveException = new IOException("unavailable") });
            Assert.Equal(1, failure);
            Assert.Equal(string.Empty, output.ToString());
            Assert.Contains("generation failed", error.ToString(), StringComparison.OrdinalIgnoreCase);

            output = new StringWriter();
            error = new StringWriter();
            Assert.Equal(
                2,
                RepositoryCheckCommand.Run(
                    ["lock-write", "unknown", root],
                    output,
                    error,
                    new FakeDependencyResolverProcess()));
            Assert.Contains("lock-write <ci|runtime>", error.ToString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Project_logo_check_covers_missing_malformed_dimension_and_hash_failures()
    {
        WithTemporaryDirectory(root =>
        {
            var missing = ProjectLogoCheck.Inspect(root);
            Assert.False(missing.Passed);
            Assert.Equal("logo is missing: assets/images/logo.png", missing.Failures.Single());

            Directory.CreateDirectory(Path.Combine(root, "assets", "images", "logo.png"));
            var directory = ProjectLogoCheck.Inspect(root);
            Assert.False(directory.Passed);
            Assert.Equal("logo is missing: assets/images/logo.png", directory.Failures.Single());
            Directory.Delete(Path.Combine(root, "assets", "images", "logo.png"));

            WritePngFixture(root, 1024, 1024, extra: [0x00], truncateTo: 8);
            var truncated = ProjectLogoCheck.Inspect(root);
            Assert.False(truncated.Passed);
            Assert.Equal("not a supported PNG logo: assets/images/logo.png", truncated.Failures.Single());

            WritePngFixture(root, 1024, 1024, extra: "not a png"u8);
            OverwriteLogoPrefix(root, "NOTPNG!!"u8);
            var signature = ProjectLogoCheck.Inspect(root);
            Assert.False(signature.Passed);
            Assert.Equal("not a supported PNG logo: assets/images/logo.png", signature.Failures.Single());

            WritePngFixture(root, 1024, 1024, extra: [], ihdrType: "IHDX"u8);
            var ihdr = ProjectLogoCheck.Inspect(root);
            Assert.False(ihdr.Passed);
            Assert.Equal("not a supported PNG logo: assets/images/logo.png", ihdr.Failures.Single());

            WritePngFixture(root, 1024, 1023, extra: [0x00]);
            var dimensions = ProjectLogoCheck.Inspect(root);
            Assert.False(dimensions.Passed);
            Assert.Equal("logo dimensions must be 1024x1024, got 1024x1023", dimensions.Failures.Single());

            WritePngFixture(root, 1024, 1024, extra: [0x00]);
            var hash = ProjectLogoCheck.Inspect(root);
            Assert.False(hash.Passed);
            Assert.Equal(
                "logo bytes do not match the preferred brand mark; "
                + "restore assets/images/logo.png from the approved Snakev2 mark",
                hash.Failures.Single());

            CopyApprovedLogo(root);
            var trailingPath = Path.Combine(root, "assets", "images", "logo.png");
            File.WriteAllBytes(trailingPath, [.. File.ReadAllBytes(trailingPath), 0x00]);
            var trailing = ProjectLogoCheck.Inspect(root);
            Assert.False(trailing.Passed);
            Assert.Equal(
                "logo bytes do not match the preferred brand mark; "
                + "restore assets/images/logo.png from the approved Snakev2 mark",
                trailing.Failures.Single());
        });
    }

    [Fact]
    public void Project_logo_command_is_isolated_from_other_checks()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDocumentationFixture(root);
            var docsOutput = new StringWriter();
            var docsError = new StringWriter();
            Assert.Equal(0, RepositoryCheckCommand.Run(["docs", root], docsOutput, docsError));
            Assert.DoesNotContain("Project logo", docsOutput.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, docsError.ToString());

            WriteVersionFixture(root);
            WriteCandidateFreezeFixture(root);
            WriteDependencyLockFixture(root);
            WriteAgentPluginFixture(root);
            WriteStationBadgeFixture(root);
            var allOutput = new StringWriter();
            var allError = new StringWriter();
            Assert.Equal(1, RepositoryCheckCommand.Run(["all", root], allOutput, allError));
            Assert.Contains("Project logo check failed:", allError.ToString(), StringComparison.Ordinal);
            Assert.Contains("logo is missing: assets/images/logo.png", allError.ToString(), StringComparison.Ordinal);

            CopyApprovedLogo(root);
            var logoOutput = new StringWriter();
            var logoError = new StringWriter();
            Assert.Equal(0, RepositoryCheckCommand.Run(["logo", root], logoOutput, logoError));
            Assert.Equal("Project logo check passed." + Environment.NewLine, logoOutput.ToString());
            Assert.Equal(string.Empty, logoError.ToString());
            Assert.DoesNotContain("Product versions aligned", logoOutput.ToString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Command_has_stable_usage_and_combined_success_paths()
    {
        var invalidOutput = new StringWriter();
        var invalidError = new StringWriter();

        var invalidCode = RepositoryCheckCommand.Run([], invalidOutput, invalidError);

        Assert.Equal(2, invalidCode);
        Assert.Equal(string.Empty, invalidOutput.ToString());
        Assert.Contains(
            "RepositoryChecks <achievement-candidates|all|badges|core-rules|docs|external-validation|freeze|interop|inventory|inventory-release|knowledge|last-stand|locks|logo|manual-matrix|materials|movement|phase-shift|rehearsal|remaining-powers|screenshots|shield|source|stable|version>",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks host-package <package-root> [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks release-matrix <download-root> <expected-revision> <Debug|Release> <output>",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks unsigned-preview <channel-root> <provenance-root> <radio-pack-root> <matrix> <version-root> <tag> <expected-revision> <output>",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks content-packs <repository-root> <manifest> [manifest ...] [--inventory <path>] [--game-version <version>] [--ruleset-id <id>] [--ruleset-version <version>]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks radio-pack <repository-root> <manifest> <output> [--curation <path>] [--inventory <path>]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks interop-upstream [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks product-review-prepare <repository-root> <release-evidence-root> <expected-revision> <release-run-id> <owner/name> <output-root>",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks radio-listening <repository-root> prepare-template <review-directory> <template-path>",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks radio-listening <repository-root> verify-inputs <review-directory> <output-path>",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks radio-listening <repository-root> review-record <review-directory> <record-path> <output-path> [require-approved]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks radio-audio <repository-root> qualify <inventory> <curation> <output> <ffmpeg> <ffprobe> <workers> <timeout-seconds> [replace]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks radio-review <repository-root> prepare <station> <inventory> <curation> <analysis> <output-root> <ffmpeg> <ffprobe> <workers> <timeout-seconds> [replace]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks radio-preview <repository-root> list <directory>",
            invalidError.ToString());
        Assert.DoesNotContain(
            "interop-upstream",
            invalidError.ToString().Split(Environment.NewLine)[0],
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "product-review-prepare",
            invalidError.ToString().Split(Environment.NewLine)[0],
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "radio-listening",
            invalidError.ToString().Split(Environment.NewLine)[0],
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "radio-audio",
            invalidError.ToString().Split(Environment.NewLine)[0],
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "radio-review",
            invalidError.ToString().Split(Environment.NewLine)[0],
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "radio-preview",
            invalidError.ToString().Split(Environment.NewLine)[0],
            StringComparison.Ordinal);
        Assert.Contains(
            "RepositoryChecks achievement-candidates-write [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks last-stand-write [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks phase-shift-write [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks shield-write [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks remaining-powers-write [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks core-rules-write [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks movement-write [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks knowledge-write [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks interop-write [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks materials-write <output> [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks materials-candidate <candidate> <expected-revision> <output> [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks rehearsal-write <output> [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks rehearsal-record <record> <expected-revision> <output> [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks stable-write <output> [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks stable-record <record> <expected-revision> <output> [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks manual-matrix-write <output> [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks manual-matrix-record <sessions-directory> <candidate> <output> [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks external-validation-write <output> [repository-root]",
            invalidError.ToString());
        Assert.Contains(
            "RepositoryChecks external-validation-record <sessions-directory> <candidate-ledger> <findings> <output> [repository-root]",
            invalidError.ToString());

        WithTemporaryDirectory(root =>
        {
            WriteAchievementCandidateFixture(root);
            WriteLastStandFixture(root);
            WritePhaseShiftFixture(root);
            WriteShieldFixture(root);
            WriteRemainingPowersFixture(root);
            WriteCoreRulesFixture(root);
            WriteMovementFixture(root);
            WriteVersionFixture(root);
            WriteDocumentationFixture(root);
            WriteReleaseMaterialsFixture(root);
            WriteReleaseRehearsalFixture(root);
            WriteStablePromotionFixture(root);
            WriteProductHandoffFixture(root);
            WriteCandidateFreezeFixture(root);
            WriteDependencyLockFixture(root);
            WriteAgentPluginFixture(root);
            CopyApprovedLogo(root);
            WriteStationBadgeFixture(root);
            WriteContentInventoryFixture(root);
            AgentKnowledgeTestRepository.Write(root);
            AgentInteropTestRepository.CopyInputs(root);
            WriteFile(
                root,
                "docs/engineering/AGENT_PLAY.md",
                "2026-07-28 2.2.0 0.18.5 0.18.4 1.0.0 "
                + "0a4aad95ce337878ad38802ebf0daa3fde76abe3f65400c86bcbb1ec0b3ab883 "
                + "6539175bfcdf43085855183e86da40ea94b166547a72b47ae9a0a390516d3acb "
                + "0.2 2026-11-17 published working-draft "
                + "1fc1b6270e3cc492ec2d24ad7a34277c6d53b9c1 "
                + "97a658b7dca3ce1b4c2266b95da300fa51d9dc4ade59d73168e5f9104272da18 "
                + "minimal-non-experimental 2026-01-26\n");
            WriteReadmeScreenshotFixture(root);
            var output = new StringWriter();
            var error = new StringWriter();

            var code = RepositoryCheckCommand.Run(["all", root], output, error);

            Assert.True(code == 0, error.ToString());
            Assert.Equal(string.Empty, error.ToString());
            Assert.Contains("Shared achievement-candidate fixture verified", output.ToString());
            Assert.Contains("Shared Last Stand fixture verified", output.ToString());
            Assert.Contains("Shared Phase Shift fixture verified", output.ToString());
            Assert.Contains("Shared Shield fixture verified", output.ToString());
            Assert.Contains("Shared Remaining Powers fixture verified", output.ToString());
            Assert.Contains("Shared Core Rules fixture verified", output.ToString());
            Assert.Contains("Shared Movement fixture verified", output.ToString());
            Assert.Contains("Agent interoperability baseline verified", output.ToString());
            Assert.Contains("Agent knowledge verified", output.ToString());
            Assert.Contains("Product versions aligned", output.ToString());
            Assert.Contains("Documentation link check passed", output.ToString());
            Assert.Contains("Candidate freeze policy check passed", output.ToString());
            Assert.Contains("Content inventory verified", output.ToString());
            Assert.Contains("Python dependency locks verified", output.ToString());
            Assert.Contains("Project logo check passed.", output.ToString());
            Assert.Contains(
                "Release-material foundation qualified; exact candidate materials remain pending.",
                output.ToString());
            Assert.Contains("rehearsal", output.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("stable", output.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Contains(
                "Manual product matrix handoff qualified; retained physical execution remains pending.",
                output.ToString());
            Assert.Contains(
                "External validation handoff qualified; controlled participant execution remains pending.",
                output.ToString());
            Assert.Contains("Station badges verified", output.ToString());
            Assert.Contains("Source policy check passed", output.ToString());
            Assert.Contains("Agent Plugin source profile passed", output.ToString());
            Assert.DoesNotContain("Agent Host package", output.ToString(), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("achievement-candidates")]
    [InlineData("last-stand")]
    [InlineData("phase-shift")]
    [InlineData("shield")]
    [InlineData("remaining-powers")]
    [InlineData("core-rules")]
    [InlineData("docs")]
    [InlineData("badges")]
    [InlineData("freeze")]
    [InlineData("inventory")]
    [InlineData("inventory-release")]
    [InlineData("knowledge")]
    [InlineData("locks")]
    [InlineData("logo")]
    [InlineData("manual-matrix")]
    [InlineData("external-validation")]
    [InlineData("materials")]
    [InlineData("rehearsal")]
    [InlineData("source")]
    [InlineData("stable")]
    [InlineData("version")]
    public void Command_runs_each_individual_check(string command)
    {
        WithTemporaryDirectory(root =>
        {
            WriteAchievementCandidateFixture(root);
            WriteLastStandFixture(root);
            WritePhaseShiftFixture(root);
            WriteShieldFixture(root);
            WriteRemainingPowersFixture(root);
            WriteCoreRulesFixture(root);
            WriteVersionFixture(root);
            WriteDocumentationFixture(root);
            WriteReleaseMaterialsFixture(root);
            WriteReleaseRehearsalFixture(root);
            WriteStablePromotionFixture(root);
            WriteProductHandoffFixture(root);
            WriteCandidateFreezeFixture(root);
            WriteDependencyLockFixture(root);
            CopyApprovedLogo(root);
            WriteStationBadgeFixture(root);
            WriteContentInventoryFixture(root);
            AgentKnowledgeTestRepository.Write(root);
            var output = new StringWriter();
            var error = new StringWriter();

            var code = RepositoryCheckCommand.Run([command, root], output, error);

            Assert.Equal(0, code);
            Assert.Equal(string.Empty, error.ToString());
            Assert.NotEqual(string.Empty, output.ToString());
        });
    }

    [Fact]
    public void Command_rejects_null_extra_unknown_and_invalid_root_arguments()
    {
        foreach (IReadOnlyList<string>? arguments in new IReadOnlyList<string>?[]
        {
            null,
            ["all", ".", "extra"],
            ["unknown"],
            ["freeze-baseline", "revision"],
            ["inventory-write", ".", "extra"],
            ["lock-write"],
            ["materials-write"],
            ["materials-candidate", "candidate.json", "revision"],
            ["rehearsal-write"],
            ["rehearsal-record", "record.json", "revision"],
            ["stable-write"],
            ["stable-record", "record.json", "revision"],
            ["manual-matrix-write"],
            ["manual-matrix-record", "sessions", "candidate"],
            ["manual-matrix", ".", "extra"],
            ["external-validation-write"],
            ["external-validation-record", "sessions", "ledger", "findings"],
            ["host-package"],
            ["host-package", "package", "repository", "extra"],
            ["release-matrix"],
            ["release-matrix", "download", "revision", "Release"],
            ["release-matrix", "download", "revision", "Release", "output", "extra"],
            ["unsigned-preview"],
            ["unsigned-preview", "channel", "provenance", "radio", "matrix", "version", "tag", "revision"],
            ["unsigned-preview", "channel", "provenance", "radio", "matrix", "version", "tag", "revision", "output", "extra"],
        })
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var code = RepositoryCheckCommand.Run(arguments, output, error);

            Assert.Equal(2, code);
            Assert.Equal(string.Empty, output.ToString());
            Assert.Contains("Usage:", error.ToString());
        }

        var invalidRootOutput = new StringWriter();
        var invalidRootError = new StringWriter();
        var invalidRootCode = RepositoryCheckCommand.Run(
            ["docs", "bad\0root"],
            invalidRootOutput,
            invalidRootError);

        Assert.Equal(2, invalidRootCode);
        Assert.Equal(string.Empty, invalidRootOutput.ToString());
        Assert.Contains("Repository root is invalid.", invalidRootError.ToString());
    }

    [Fact]
    public void Command_writes_inventory_and_reports_generation_failures()
    {
        WithTemporaryDirectory(root =>
        {
            WriteFile(root, "assets/file.txt", "value");
            var policy = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["assetRoot"] = "assets",
                ["rules"] = new JsonArray(
                    new JsonObject
                    {
                        ["id"] = "text",
                        ["patterns"] = new JsonArray("file.txt"),
                        ["role"] = "fixture",
                        ["packId"] = "fixture",
                        ["runtimeUse"] = "required",
                        ["shipStatus"] = "approved",
                        ["rights"] = new JsonObject
                        {
                            ["status"] = "cleared",
                            ["source"] = "fixture",
                            ["license"] = "MIT",
                            ["attribution"] = "none",
                            ["reviewNote"] = "approved fixture",
                        },
                    }),
            };
            WriteFile(root, "config/content_policy.json", RenderJson(policy));
            var output = new StringWriter();
            var error = new StringWriter();

            var code = RepositoryCheckCommand.Run(["inventory-write", root], output, error);

            Assert.Equal(0, code);
            Assert.Contains("Content inventory written", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, error.ToString());

            Directory.Delete(Path.Combine(root, "assets"), recursive: true);
            output = new StringWriter();
            error = new StringWriter();
            code = RepositoryCheckCommand.Run(["inventory-write", root], output, error);

            Assert.Equal(1, code);
            Assert.Equal(string.Empty, output.ToString());
            Assert.Contains("Content inventory generation failed:", error.ToString(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Release_material_commands_write_exact_handoffs_and_propagate_failures()
    {
        WithTemporaryDirectory(root =>
        {
            WriteVersionFixture(root);
            WriteReleaseMaterialsFixture(root);
            var candidatePath = WriteReleaseMaterialsCandidate(root);
            var output = new StringWriter();
            var error = new StringWriter();

            var inspectCode = RepositoryCheckCommand.Run(["materials", root], output, error);

            Assert.Equal(0, inspectCode);
            Assert.Equal(
                "Release-material foundation qualified; exact candidate materials remain pending."
                + Environment.NewLine,
                output.ToString());
            Assert.Equal(string.Empty, error.ToString());
            Assert.False(File.Exists(Path.Combine(root, "release-materials-handoff.json")));

            output = new StringWriter();
            error = new StringWriter();
            var foundationCode = RepositoryCheckCommand.Run(
                ["materials-write", "TestResults/foundation.json", root],
                output,
                error);

            Assert.Equal(0, foundationCode);
            Assert.Equal(
                "Release-material foundation qualified; exact candidate materials remain pending."
                + Environment.NewLine,
                output.ToString());
            Assert.Equal(string.Empty, error.ToString());
            Assert.True(File.Exists(Path.Combine(root, "TestResults", "foundation.json")));

            output = new StringWriter();
            error = new StringWriter();
            var candidateCode = RepositoryCheckCommand.Run(
                [
                    "materials-candidate",
                    Path.GetRelativePath(root, candidatePath),
                    new string('a', 40),
                    "TestResults/candidate.json",
                    root,
                ],
                output,
                error);

            Assert.Equal(0, candidateCode);
            Assert.Equal(
                "Exact-candidate release-material structure qualified; separate release gates remain pending."
                + Environment.NewLine,
                output.ToString());
            Assert.Equal(string.Empty, error.ToString());
            Assert.True(File.Exists(Path.Combine(root, "TestResults", "candidate.json")));

            output = new StringWriter();
            error = new StringWriter();
            var defaultRootShapeCode = RepositoryCheckCommand.Run(
                [
                    "materials-candidate",
                    candidatePath,
                    new string('a', 40),
                    Path.Combine(root, "TestResults", "default-root.json"),
                ],
                output,
                error);

            Assert.Equal(1, defaultRootShapeCode);
            Assert.Equal(string.Empty, output.ToString());
            Assert.StartsWith(
                "Release materials check failed:" + Environment.NewLine,
                error.ToString(),
                StringComparison.Ordinal);

            File.Delete(Path.Combine(root, "PRIVACY.md"));
            output = new StringWriter();
            error = new StringWriter();
            var failureCode = RepositoryCheckCommand.Run(
                ["materials-write", "TestResults/failed.json", root],
                output,
                error);

            Assert.Equal(1, failureCode);
            Assert.Equal(string.Empty, output.ToString());
            Assert.StartsWith(
                "Release materials check failed:" + Environment.NewLine,
                error.ToString(),
                StringComparison.Ordinal);
            Assert.Contains("PRIVACY.md", error.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(root, "TestResults", "failed.json")));
        });
    }

    [Fact]
    public void Release_rehearsal_commands_write_foundation_and_propagate_record_failures()
    {
        WithTemporaryDirectory(root =>
        {
            WriteVersionFixture(root);
            WriteReleaseMaterialsFixture(root);
            WriteReleaseRehearsalFixture(root);
            var output = new StringWriter();
            var error = new StringWriter();

            var inspectCode = RepositoryCheckCommand.Run(["rehearsal", root], output, error);

            Assert.Equal(0, inspectCode);
            Assert.NotEqual(string.Empty, output.ToString());
            Assert.Contains("rehearsal", output.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(string.Empty, error.ToString());
            Assert.False(File.Exists(Path.Combine(root, "release-rehearsal-handoff.json")));

            output = new StringWriter();
            error = new StringWriter();
            var foundationCode = RepositoryCheckCommand.Run(
                ["rehearsal-write", "TestResults/foundation.json", root],
                output,
                error);

            Assert.Equal(0, foundationCode);
            Assert.NotEqual(string.Empty, output.ToString());
            Assert.Equal(string.Empty, error.ToString());
            Assert.True(File.Exists(Path.Combine(root, "TestResults", "foundation.json")));

            output = new StringWriter();
            error = new StringWriter();
            var recordCode = RepositoryCheckCommand.Run(
                [
                    "rehearsal-record",
                    "retained/missing-record.json",
                    new string('a', 40),
                    "TestResults/record.json",
                    root,
                ],
                output,
                error);

            Assert.Equal(1, recordCode);
            Assert.Equal(string.Empty, output.ToString());
            Assert.Contains("check failed:", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("record", error.ToString(), StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Stable_promotion_commands_write_foundation_and_propagate_record_failures()
    {
        WithTemporaryDirectory(root =>
        {
            WriteVersionFixture(root);
            WriteStablePromotionFixture(root);
            var output = new StringWriter();
            var error = new StringWriter();

            var inspectCode = RepositoryCheckCommand.Run(["stable", root], output, error);

            Assert.Equal(0, inspectCode);
            Assert.NotEqual(string.Empty, output.ToString());
            Assert.Contains("stable", output.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(string.Empty, error.ToString());
            Assert.False(File.Exists(Path.Combine(root, "stable-promotion-handoff.json")));

            output = new StringWriter();
            error = new StringWriter();
            var foundationCode = RepositoryCheckCommand.Run(
                ["stable-write", "TestResults/foundation.json", root],
                output,
                error);

            Assert.Equal(0, foundationCode);
            Assert.NotEqual(string.Empty, output.ToString());
            Assert.Equal(string.Empty, error.ToString());
            Assert.True(File.Exists(Path.Combine(root, "TestResults", "foundation.json")));

            output = new StringWriter();
            error = new StringWriter();
            var recordCode = RepositoryCheckCommand.Run(
                [
                    "stable-record",
                    "retained/missing-record.json",
                    new string('a', 40),
                    "TestResults/record.json",
                    root,
                ],
                output,
                error);

            Assert.Equal(1, recordCode);
            Assert.Equal(string.Empty, output.ToString());
            Assert.Contains("check failed:", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("record", error.ToString(), StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Command_reports_check_failures_on_standard_error()
    {
        WithTemporaryDirectory(root =>
        {
            WriteDocumentationFixture(root);
            File.Delete(Path.Combine(root, "SUPPORT.md"));
            var output = new StringWriter();
            var error = new StringWriter();

            var code = RepositoryCheckCommand.Run(["docs", root], output, error);

            Assert.Equal(1, code);
            Assert.Equal(string.Empty, output.ToString());
            Assert.Contains("Documentation check failed:", error.ToString());
            Assert.Contains("missing canonical document: SUPPORT.md", error.ToString());
        });
    }

    [Fact]
    public void Current_repository_passes_native_repository_checks()
    {
        var root = ResolveRepositoryRoot();

        var version = ProductVersionCheck.Inspect(root);
        var docs = DocumentationCheck.Inspect(root);
        var freeze = CandidateFreezeCheck.Inspect(root);
        var inventory = ContentInventoryCheck.Inspect(root);
        var locks = DependencyLockCheck.Inspect(root);
        var logo = ProjectLogoCheck.Inspect(root);
        var source = SourcePolicyCheck.Inspect(root);
        var badges = StationBadgeCheck.Inspect(root);
        var plugin = AgentPluginCheck.Inspect(
            Path.Combine(root, "integrations", "vibesnake-agent-plugin"));

        Assert.True(version.Passed, string.Join(Environment.NewLine, version.Failures));
        Assert.True(docs.Passed, string.Join(Environment.NewLine, docs.Failures));
        Assert.True(freeze.Passed, string.Join(Environment.NewLine, freeze.Failures));
        Assert.True(inventory.Passed, string.Join(Environment.NewLine, inventory.Failures));
        Assert.True(locks.Passed, string.Join(Environment.NewLine, locks.Failures));
        Assert.Equal(52, DependencyLockCheck.CheckProfile(root, "ci"));
        Assert.Equal(4, DependencyLockCheck.CheckProfile(root, "runtime"));
        Assert.True(logo.Passed, string.Join(Environment.NewLine, logo.Failures));
        Assert.True(source.Passed, string.Join(Environment.NewLine, source.Failures));
        Assert.True(badges.Passed, string.Join(Environment.NewLine, badges.Failures));
        Assert.True(plugin.Passed, string.Join(Environment.NewLine, plugin.Failures));
    }

    private static void WriteCandidateFreezeFixture(
        string root,
        bool prerequisitesPassed = false,
        string state = "pre-freeze",
        JsonObject? activation = null)
    {
        WriteFile(root, "surface/rules/Direct.cs", "direct\n");
        WriteFile(root, "surface/rules/Nested/Nested.cs", "nested\n");
        WriteFile(root, "surface/rules/ReplayContracts.cs", "replay\n");
        WriteFile(root, "surface/rules/obj/Generated.cs", "generated\n");
        WriteFile(root, "surface/save/Persistence.cs", "save\n");
        WriteFile(root, "surface/content.json", "{}\n");
        WriteFile(root, "surface/input.cs", "input\n");
        WriteFile(root, "surface/accessibility.cs", "accessibility\n");

        var gateState = prerequisitesPassed ? "passed" : "open";
        var policy = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["policyId"] = "candidate-freeze-policy-v1",
            ["candidateVersion"] = "0.9.0",
            ["promotionVersion"] = "1.0.0",
            ["state"] = state,
            ["activation"] = activation ?? new JsonObject
            {
                ["candidateRevision"] = null,
                ["activatedUtc"] = null,
                ["baselineManifest"] = null,
                ["baselineSha256"] = null,
            },
            ["prerequisiteGates"] = new JsonArray(
                CandidateGate("0.8.0-acceptance", gateState),
                CandidateGate("clean-revision", gateState),
                CandidateGate("green-ci", gateState),
                CandidateGate("release-matrix-ready", gateState)),
            ["frozenContracts"] = new JsonArray(
                CandidateContract("rules", "surface/rules/**/*.cs"),
                CandidateContract("save-schemas", "surface/save/**/*.cs"),
                CandidateContract("replay-schema", "surface/rules/Replay*.cs"),
                CandidateContract("content-manifests", "surface/content.json"),
                CandidateContract("input-defaults", "surface/input.cs"),
                CandidateContract("accessibility-defaults", "surface/accessibility.cs")),
            ["allowedChangeKinds"] = JsonStrings(
                "defect",
                "compatibility",
                "performance",
                "documentation",
                "release-operation"),
            ["requiredChangeEvidence"] = JsonStrings(
                "changeKind",
                "failedGate",
                "severity",
                "reproduction",
                "verification",
                "affectedFrozenContracts",
                "risk",
                "rollback"),
            ["severityPolicy"] = new JsonArray(
                CandidateSeverity("P0", "always-blocks"),
                CandidateSeverity("P1", "always-blocks"),
                CandidateSeverity("P2", "decision-required"),
                CandidateSeverity("P3", "known-issue-eligible")),
        };
        WriteCandidateFreezePolicy(root, policy);
    }

    private static JsonObject CandidateGate(string id, string state) =>
        new() { ["id"] = id, ["state"] = state };

    private static JsonObject CandidateContract(string id, params string[] patterns) =>
        new() { ["id"] = id, ["pathPatterns"] = JsonStrings(patterns) };

    private static JsonObject CandidateSeverity(string id, string releaseEffect) =>
        new() { ["id"] = id, ["releaseEffect"] = releaseEffect };

    private static JsonObject CandidateActivation(
        string revision,
        string generatedUtc,
        string baselineSha256) =>
        new()
        {
            ["candidateRevision"] = revision,
            ["activatedUtc"] = generatedUtc,
            ["baselineManifest"] = "config/candidate_freeze_baseline_v1.json",
            ["baselineSha256"] = baselineSha256,
        };

    private static JsonArray JsonStrings(params string[] values) =>
        new(values.Select(value => JsonValue.Create(value)).ToArray());

    private static JsonObject ReadCandidateFreezePolicy(string root) =>
        JsonNode.Parse(File.ReadAllText(
            Path.Combine(root, "config", "candidate_freeze_policy_v1.json"),
            Encoding.UTF8))!.AsObject();

    private static void WriteCandidateFreezePolicy(string root, JsonObject policy) =>
        WriteFile(root, "config/candidate_freeze_policy_v1.json", RenderJson(policy));

    private static string RenderJson(JsonNode node) =>
        node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";

    private static void ActivateCandidateFreeze(string root)
    {
        const string generatedUtc = "2026-08-21T12:00:00Z";
        var revision = "a".PadLeft(40, 'a');
        WriteCandidateFreezeFixture(root, prerequisitesPassed: true);
        var baseline = CandidateFreezeCheck.BuildBaselineJson(root, revision, generatedUtc);
        WriteFile(root, "config/candidate_freeze_baseline_v1.json", baseline);
        var baselineHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(baseline)));
        WriteCandidateFreezeFixture(
            root,
            prerequisitesPassed: true,
            state: "frozen",
            activation: CandidateActivation(revision, generatedUtc, baselineHash));
    }

    private static void UpdateCandidateBaselineHash(string root)
    {
        var manifestPath = Path.Combine(root, "config", "candidate_freeze_baseline_v1.json");
        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(manifestPath)));
        var policy = ReadCandidateFreezePolicy(root);
        policy["activation"]!["baselineSha256"] = hash;
        WriteCandidateFreezePolicy(root, policy);
    }

    private static void WriteVersionFixture(string root)
    {
        WriteFile(root, "VERSION", "0.3.0-alpha.1\n");
        WriteFile(root, "pyproject.toml", "version = \"0.3.0a1\"\n");
        WriteFile(
            root,
            "game/scripts/ProductIdentity.cs",
            "public const string AppVersion = \"0.3.0-alpha.1\";\n");
        WriteFile(root, "src/vibesnake/__init__.py", "__version__ = \"0.3.0a1\"\n");
    }

    private static void WriteDependencyLockInputs(string root)
    {
        if (!File.Exists(Path.Combine(root, "pyproject.toml")))
        {
            WriteFile(root, "pyproject.toml", "[project]\nname = \"fixture\"\n");
        }

        WriteFile(root, "requirements.txt", "runtime>=1\n");
        WriteFile(root, "requirements-dev.txt", "-r requirements.txt\ntest>=2\n");
        WriteFile(root, "requirements-runtime.txt", "-r requirements.txt\n");
    }

    private static string RenderDependencyLock(string root, string profile)
    {
        var inputs = profile == "ci"
            ? new[] { "pyproject.toml", "requirements.txt", "requirements-dev.txt" }
            : ["pyproject.toml", "requirements.txt", "requirements-runtime.txt"];
        var digest = DependencyLockCheck.ComputeInputDigest(root, inputs);
        var raw = "# uv generated header\n"
            + "runtime==1.2.3 \\\n"
            + $"    --hash=sha256:{new string('a', 64)}\n"
            + "test==2.4.0 ; python_version >= '3.11' \\\n"
            + $"    --hash=sha256:{new string('b', 64)}\n";
        return DependencyLockCheck.RenderGeneratedLock(raw, digest, profile);
    }

    private static void WriteDependencyLockFixture(string root)
    {
        WriteDependencyLockInputs(root);
        WriteFile(root, "requirements-ci.lock", RenderDependencyLock(root, "ci"));
        WriteFile(root, "requirements-runtime.lock", RenderDependencyLock(root, "runtime"));
    }

    private static void WriteDocumentationFixture(string root)
    {
        string[] rootDocuments =
        [
            "README.md",
            "ROADMAP.md",
            "AGENTS.md",
            "CHANGELOG.md",
            "CODE_OF_CONDUCT.md",
            "CONTRIBUTING.md",
            "SECURITY.md",
            "SUPPORT.md",
        ];
        string[] supportingDocuments =
        [
            "assets/README.md",
            "assets/ai/README.md",
            "config/README.md",
            "data/README.md",
            "native/README.md",
            "scripts/README.md",
            "scripts/manual/README.md",
            "tests/README.md",
            "docs/research/README.md",
        ];
        foreach (var path in rootDocuments.Concat(supportingDocuments))
        {
            WriteFile(root, path, "# Document\n");
        }

        WriteFile(root, "docs/guide.md", "# Guide\n");
    }

    private static void WriteReleaseMaterialsFixture(string root)
    {
        var repositoryRoot = ResolveRepositoryRoot();
        var contractSource = Path.Combine(
            repositoryRoot,
            "config",
            "release_materials_v1.json");
        var contractDestination = Path.Combine(
            root,
            "config",
            "release_materials_v1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(contractDestination)!);
        File.Copy(contractSource, contractDestination, overwrite: true);

        string[] documentPaths =
        [
            "README.md",
            "docs/guides/PLAYER_GUIDE.md",
            "docs/guides/ACCESSIBILITY.md",
            "PRIVACY.md",
            "SUPPORT.md",
            "docs/guides/RECOVERY.md",
            "docs/release/KNOWN_ISSUES.md",
            "THIRD_PARTY_NOTICES.md",
            "CREDITS.md",
            "CHANGELOG.md",
        ];
        foreach (var (path, index) in documentPaths.Select((path, index) => (path, index)))
        {
            WriteFile(
                root,
                path,
                $"# Release document {index}\n\n"
                + string.Concat(
                    Enumerable.Repeat(
                        "Verified release guidance and candidate evidence remain explicit. ",
                        4))
                + "\n");
        }
    }

    private static void WriteProductHandoffFixture(string root)
    {
        var repositoryRoot = ResolveRepositoryRoot();
        foreach (var relativePath in new[]
        {
            "config/qa_manual_product_matrix_v2.json",
            "config/qa_external_validation_v1.json",
            "config/qa_human_playtest_protocol.json",
        })
        {
            var destination = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(
                Path.Combine(repositoryRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)),
                destination,
                overwrite: true);
        }

        if (!File.Exists(Path.Combine(root, "docs", "guides", "ACCESSIBILITY.md")))
        {
            WriteFile(root, "docs/guides/ACCESSIBILITY.md", "# Accessibility\n");
        }

        WriteFile(root, "docs/release/MANUAL_PRODUCT_MATRIX.md", "# Manual product matrix\n");
    }

    private static void WriteReleaseRehearsalFixture(string root)
    {
        var repositoryRoot = ResolveRepositoryRoot();
        foreach (var relativePath in new[]
        {
            "config/release_materials_acceptance_v1.json",
            "config/release_rehearsal_v1.json",
            "config/release_signing_policy.json",
        })
        {
            var destination = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(
                Path.Combine(repositoryRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)),
                destination,
                overwrite: true);
        }

        WriteFile(root, "docs/release/PACKAGING.md", "# Packaging\n\nVerified packaging route.\n");
        WriteFile(root, "docs/release/SIGNING.md", "# Signing\n\nVerified signing route.\n");
        if (!File.Exists(Path.Combine(root, "docs", "guides", "RECOVERY.md")))
        {
            WriteFile(root, "docs/guides/RECOVERY.md", "# Recovery\n\nVerified recovery route.\n");
        }
    }

    private static void WriteStablePromotionFixture(string root)
    {
        var repositoryRoot = ResolveRepositoryRoot();
        foreach (var relativePath in new[]
        {
            "config/stable_promotion_v1.json",
            "config/stable_upstream_acceptance_v1.json",
        })
        {
            var destination = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(
                Path.Combine(repositoryRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)),
                destination,
                overwrite: true);
        }
    }

    private static string WriteReleaseMaterialsCandidate(string root)
    {
        string[] documentPaths =
        [
            "README.md",
            "docs/guides/PLAYER_GUIDE.md",
            "docs/guides/ACCESSIBILITY.md",
            "PRIVACY.md",
            "SUPPORT.md",
            "docs/guides/RECOVERY.md",
            "docs/release/KNOWN_ISSUES.md",
            "THIRD_PARTY_NOTICES.md",
            "CREDITS.md",
            "CHANGELOG.md",
        ];
        string[] platforms = ["windows-x64", "macos-universal", "linux-x64"];
        string[] inputDevices =
        [
            "keyboard",
            "mouse",
            "xbox-layout-controller",
            "playstation-layout-controller",
        ];
        string[] screenshotRoles =
        [
            "main-menu",
            "classic-gameplay",
            "vibe-gameplay",
            "controls-remapping",
            "accessibility-settings",
            "spectator-and-replay",
        ];
        string[] videoRoles = ["gameplay-overview", "accessibility-and-input"];
        string[] claimIds =
        [
            "native-three-platform-player",
            "offline-core-play",
            "keyboard-mouse-controller",
            "nine-integrated-powers",
            "accessibility-features",
            "local-save-recovery",
            "optional-pack-boundary",
            "no-account-required",
        ];

        const string inputEvidencePath = "evidence/input.json";
        const string claimEvidencePath = "evidence/claim.json";
        const string screenshotPath = "media/screenshot.png";
        const string videoPath = "media/video.mp4";
        WriteFile(root, "retained/" + inputEvidencePath, "retained physical input evidence\n");
        WriteFile(root, "retained/" + claimEvidencePath, "retained claim evidence\n");

        var screenshotDestination = Path.Combine(
            root,
            "retained",
            "media",
            "screenshot.png");
        Directory.CreateDirectory(Path.GetDirectoryName(screenshotDestination)!);
        File.Copy(
            Path.Combine(ResolveRepositoryRoot(), "assets", "images", "logo.png"),
            screenshotDestination,
            overwrite: true);
        File.WriteAllBytes(
            Path.Combine(root, "retained", "media", "video.mp4"),
            ValidReleaseMaterialsMp4());

        var documentationSha256 = new JsonObject();
        foreach (var path in documentPaths)
        {
            documentationSha256[path] = Convert.ToHexStringLower(
                SHA256.HashData(File.ReadAllBytes(Path.Combine(root, path.Replace(
                    '/',
                    Path.DirectorySeparatorChar)))));
        }

        var artifactManifestSha256ByPlatform = new JsonObject();
        var downloadBytesByPlatform = new JsonObject();
        var installedBytesByPlatform = new JsonObject();
        var supportedOperatingSystemsByPlatform = new JsonObject();
        var saveLocationsByPlatform = new JsonObject();
        foreach (var (platform, index) in platforms.Select((platform, index) => (platform, index)))
        {
            artifactManifestSha256ByPlatform[platform] = new string((char)('a' + index), 64);
            downloadBytesByPlatform[platform] = 1000 + index;
            installedBytesByPlatform[platform] = 2000 + index;
            supportedOperatingSystemsByPlatform[platform] = new JsonArray(
                $"Supported {platform} version");
            saveLocationsByPlatform[platform] = $"Documented {platform} save location";
        }

        var inputEvidencePathsByDevice = new JsonObject();
        foreach (var inputDevice in inputDevices)
        {
            inputEvidencePathsByDevice[inputDevice] = new JsonArray(inputEvidencePath);
        }

        var screenshotPathsByRole = new JsonObject();
        foreach (var role in screenshotRoles)
        {
            screenshotPathsByRole[role] = new JsonArray(screenshotPath);
        }

        var videoPathsByRole = new JsonObject();
        foreach (var role in videoRoles)
        {
            videoPathsByRole[role] = new JsonArray(videoPath);
        }

        var marketingClaims = new JsonArray();
        foreach (var claimId in claimIds)
        {
            marketingClaims.Add(new JsonObject
            {
                ["claimId"] = claimId,
                ["statement"] = $"Verified candidate claim for {claimId}.",
                ["evidencePaths"] = new JsonArray(claimEvidencePath),
            });
        }

        var retainedFileSha256 = new JsonObject();
        foreach (var path in new[]
        {
            claimEvidencePath,
            inputEvidencePath,
            screenshotPath,
            videoPath,
        })
        {
            retainedFileSha256[path] = Convert.ToHexStringLower(
                SHA256.HashData(File.ReadAllBytes(Path.Combine(
                    root,
                    "retained",
                    path.Replace('/', Path.DirectorySeparatorChar)))));
        }

        var candidate = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["kind"] = "vibesnake-release-materials-candidate-v1",
            ["sourceRevision"] = new string('a', 40),
            ["appVersion"] = "0.3.0-alpha.1",
            ["artifactManifestSha256ByPlatform"] = artifactManifestSha256ByPlatform,
            ["downloadBytesByPlatform"] = downloadBytesByPlatform,
            ["installedBytesByPlatform"] = installedBytesByPlatform,
            ["supportedOperatingSystemsByPlatform"] = supportedOperatingSystemsByPlatform,
            ["inputDeviceIds"] = new JsonArray(
                inputDevices.Select(value => JsonValue.Create(value)).ToArray()),
            ["inputEvidencePathsByDevice"] = inputEvidencePathsByDevice,
            ["offlineBehavior"] = "core-play-requires-no-account-or-network",
            ["saveLocationsByPlatform"] = saveLocationsByPlatform,
            ["coreContentBytes"] = 500,
            ["optionalContentBytes"] = 300,
            ["documentationSha256"] = documentationSha256,
            ["screenshotPathsByRole"] = screenshotPathsByRole,
            ["videoPathsByRole"] = videoPathsByRole,
            ["retainedFileSha256"] = retainedFileSha256,
            ["marketingClaims"] = marketingClaims,
        };
        WriteFile(root, "retained/candidate.json", RenderJson(candidate));
        return Path.Combine(root, "retained", "candidate.json");
    }

    private static byte[] ValidReleaseMaterialsMp4()
    {
        var provisional = BuildReleaseMaterialsMp4(1);
        return BuildReleaseMaterialsMp4(checked((uint)(provisional.Length - 1)));
    }

    private static byte[] BuildReleaseMaterialsMp4(uint chunkOffset)
    {
        using var output = new MemoryStream();
        WriteReleaseMaterialsBox(
            output,
            "ftyp",
            [.. Encoding.ASCII.GetBytes("isom"), 0, 0, 0, 0, .. Encoding.ASCII.GetBytes("isom")]);

        var movieHeader = ReleaseMaterialsBox(
            "mvhd",
            [.. new byte[12], .. ReleaseMaterialsUInt32(1000), .. ReleaseMaterialsUInt32(1000)]);
        var trackHeader = ReleaseMaterialsBox(
            "tkhd",
            [
                0, 0, 0, 1,
                .. new byte[8],
                .. ReleaseMaterialsUInt32(1),
                .. new byte[4],
                .. ReleaseMaterialsUInt32(1000),
            ]);
        var mediaHeader = ReleaseMaterialsBox(
            "mdhd",
            [.. new byte[12], .. ReleaseMaterialsUInt32(1000), .. ReleaseMaterialsUInt32(1000)]);
        var handler = ReleaseMaterialsBox(
            "hdlr",
            [.. new byte[8], .. Encoding.ASCII.GetBytes("vide")]);
        var sampleEntry = ReleaseMaterialsBox("avc1", ReleaseMaterialsVisualSampleEntry());
        var sampleDescriptions = ReleaseMaterialsBox(
            "stsd",
            [.. new byte[4], .. ReleaseMaterialsUInt32(1), .. sampleEntry]);
        var timeToSample = ReleaseMaterialsBox(
            "stts",
            [
                .. new byte[4],
                .. ReleaseMaterialsUInt32(1),
                .. ReleaseMaterialsUInt32(1),
                .. ReleaseMaterialsUInt32(1000),
            ]);
        var sampleToChunk = ReleaseMaterialsBox(
            "stsc",
            [
                .. new byte[4],
                .. ReleaseMaterialsUInt32(1),
                .. ReleaseMaterialsUInt32(1),
                .. ReleaseMaterialsUInt32(1),
                .. ReleaseMaterialsUInt32(1),
            ]);
        var sampleSizes = ReleaseMaterialsBox(
            "stsz",
            [.. new byte[4], .. ReleaseMaterialsUInt32(1), .. ReleaseMaterialsUInt32(1)]);
        var chunkOffsets = ReleaseMaterialsBox(
            "stco",
            [.. new byte[4], .. ReleaseMaterialsUInt32(1), .. ReleaseMaterialsUInt32(chunkOffset)]);
        var sampleTable = ReleaseMaterialsBox(
            "stbl",
            [.. sampleDescriptions, .. timeToSample, .. sampleToChunk, .. sampleSizes, .. chunkOffsets]);
        var mediaInformation = ReleaseMaterialsBox("minf", sampleTable);
        var media = ReleaseMaterialsBox("mdia", [.. mediaHeader, .. handler, .. mediaInformation]);
        var track = ReleaseMaterialsBox("trak", [.. trackHeader, .. media]);
        WriteReleaseMaterialsBox(output, "moov", [.. movieHeader, .. track]);
        WriteReleaseMaterialsBox(output, "mdat", [0]);
        return output.ToArray();
    }

    private static byte[] ReleaseMaterialsBox(string type, byte[] payload)
    {
        using var output = new MemoryStream();
        WriteReleaseMaterialsBox(output, type, payload);
        return output.ToArray();
    }

    private static byte[] ReleaseMaterialsUInt32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] ReleaseMaterialsVisualSampleEntry()
    {
        var value = new byte[78];
        BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(24), 1);
        BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt32BigEndian(value.AsSpan(28), 0x0048_0000);
        BinaryPrimitives.WriteUInt32BigEndian(value.AsSpan(32), 0x0048_0000);
        BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(40), 1);
        BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(74), 0x18);
        BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(76), ushort.MaxValue);
        return
        [
            .. value,
            .. ReleaseMaterialsBox(
                "avcC",
                [
                    1, 0x42, 0, 0x1e, 0xff, 0xe1,
                    0, 4, 0x67, 0x42, 0, 0x1e,
                    1, 0, 2, 0x68, 0xce,
                ]),
        ];
    }

    private static void WriteReleaseMaterialsBox(Stream output, string type, byte[] payload)
    {
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, checked((uint)(payload.Length + 8)));
        output.Write(size);
        output.Write(Encoding.ASCII.GetBytes(type));
        output.Write(payload);
    }

    private static void WriteAgentPluginFixture(string root)
    {
        WriteFile(
            root,
            "integrations/vibesnake-agent-plugin/plugin.json",
            """
            {
              "$schema": "https://agent-plugins.org/schemas/1.0.0/plugin.schema.json",
              "name": "vibesnake-agent",
              "version": "0.17.0",
              "description": "Play deterministic Vibe Snake matches through the local MCP host."
            }
            """ + "\n");
        WriteFile(
            root,
            "integrations/vibesnake-agent-plugin/skills/play-vibesnake/SKILL.md",
            """
            ---
            name: play-vibesnake
            description: Play deterministic Vibe Snake matches through the local MCP host.
            ---

            # Play Vibe Snake
            """ + "\n");
    }

    private static void WriteAchievementCandidateFixture(string root)
    {
        var result = AchievementCandidateFixtureCheck.Write(root);
        Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
    }

    private static void WriteLastStandFixture(string root)
    {
        var result = LastStandFixtureCheck.Write(root);
        Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
    }

    private static void WritePhaseShiftFixture(string root)
    {
        var result = PhaseShiftFixtureCheck.Write(root);
        Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
    }

    private static void WriteShieldFixture(string root)
    {
        var result = ShieldFixtureCheck.Write(root);
        Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
    }

    private static void WriteRemainingPowersFixture(string root)
    {
        var result = RemainingPowersFixtureCheck.Write(root);
        Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
    }

    private static void WriteCoreRulesFixture(string root)
    {
        var result = CoreRulesFixtureCheck.Write(root);
        Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
    }

    private static void WriteMovementFixture(string root)
    {
        var result = MovementFixtureCheck.Write(root);
        Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
    }

    private static void WriteStationBadgeFixture(string root)
    {
        var result = StationBadgeCheck.Write(root);
        Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
    }

    private static void WriteContentInventoryFixture(string root)
    {
        var policy = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["assetRoot"] = "assets",
            ["rules"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "images",
                    ["patterns"] = new JsonArray("images/*.png", "images/**/*.png"),
                    ["role"] = "fixture-image",
                    ["packId"] = "fixture-pack",
                    ["runtimeUse"] = "required",
                    ["shipStatus"] = "approved",
                    ["rights"] = new JsonObject
                    {
                        ["status"] = "cleared",
                        ["source"] = "repository check fixture",
                        ["license"] = "Apache-2.0",
                        ["attribution"] = "fixture",
                        ["reviewNote"] = "fixture assets are approved",
                    },
                },
                new JsonObject
                {
                    ["id"] = "documentation",
                    ["patterns"] = new JsonArray("*.md", "ai/*.md"),
                    ["role"] = "fixture-documentation",
                    ["packId"] = "fixture-development",
                    ["runtimeUse"] = "none",
                    ["shipStatus"] = "excluded",
                    ["rights"] = new JsonObject
                    {
                        ["status"] = "cleared",
                        ["source"] = "repository check fixture",
                        ["license"] = "Apache-2.0",
                        ["attribution"] = "fixture",
                        ["reviewNote"] = "fixture documentation is excluded",
                    },
                }),
        };
        WriteFile(root, "config/content_policy.json", RenderJson(policy));
        var result = ContentInventoryCheck.Write(root);
        Assert.True(result.Passed, string.Join(Environment.NewLine, result.Failures));
    }

    private static void WriteFile(string root, string relativePath, string source)
    {
        var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, source, new UTF8Encoding(false));
    }

    private static void WriteReadmeScreenshotFixture(string root)
    {
        var repositoryRoot = ResolveRepositoryRoot();
        var screenshotDirectory = Path.Combine(root, "docs", "images", "screenshots");
        Directory.CreateDirectory(screenshotDirectory);
        var files = new[]
        {
            "main-menu.png",
            "powers-run.png",
            "customization.png",
            "ai-channel.png",
        };
        foreach (var file in files)
        {
            File.Copy(
                Path.Combine(repositoryRoot, "docs", "images", "screenshots", file),
                Path.Combine(screenshotDirectory, file));
        }

        File.AppendAllText(
            Path.Combine(root, "README.md"),
            string.Join(
                "\n",
                files.Select(file => $"docs/images/screenshots/{file}"))
                + "\n",
            new UTF8Encoding(false));
        WriteFile(root, "game/screenshot-source.cs", "source\n");
        WriteFile(root, "native/src/VibeSnake.Rules/screenshot-source.cs", "rules\n");
        WriteFile(root, "native/src/VibeSnake.Persistence/screenshot-source.cs", "persistence\n");
        WriteFile(root, "native/toolchain.json", "{}\n");
        WriteFile(root, "native/tools/RepositoryChecks/BoundedProcessRunner.cs", "processes\n");
        WriteFile(root, "native/tools/RepositoryChecks/ContentInventoryCheck.cs", "inventory\n");
        WriteFile(root, "native/tools/RepositoryChecks/ReadmeScreenshotCheck.cs", "screenshots\n");
        WriteFile(root, "native/tools/RepositoryChecks/PngHeaderReader.cs", "png\n");
        var sourceFingerprint = ReadmeScreenshotCheck.ComputeSourceFingerprint(root);
        WriteFile(
            root,
            "docs/images/screenshots/manifest.json",
            ReadmeScreenshotCheck.RenderManifest(root, sourceFingerprint));
    }

    private static void CopyApprovedLogo(string root)
    {
        var destination = Path.Combine(root, "assets", "images", "logo.png");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(
            Path.Combine(ResolveRepositoryRoot(), "assets", "images", "logo.png"),
            destination,
            overwrite: true);
    }

    private static void WritePngFixture(
        string root,
        uint width,
        uint height,
        ReadOnlySpan<byte> extra,
        ReadOnlySpan<byte> ihdrType = default,
        int? truncateTo = null)
    {
        var path = Path.Combine(root, "assets", "images", "logo.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new byte[24 + extra.Length];
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 13);
        if (ihdrType.IsEmpty)
        {
            "IHDR"u8.CopyTo(bytes.AsSpan(12));
        }
        else
        {
            ihdrType.CopyTo(bytes.AsSpan(12));
        }

        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), height);
        extra.CopyTo(bytes.AsSpan(24));
        File.WriteAllBytes(path, truncateTo is null ? bytes : bytes.AsSpan(0, truncateTo.Value).ToArray());
    }

    private static void OverwriteLogoPrefix(string root, ReadOnlySpan<byte> prefix)
    {
        var path = Path.Combine(root, "assets", "images", "logo.png");
        var bytes = File.ReadAllBytes(path);
        prefix.CopyTo(bytes);
        File.WriteAllBytes(path, bytes);
    }

    private static void WithTemporaryDirectory(Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "vibesnake-repository-checks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private sealed record ResolverCall(
        string Executable,
        string[] Arguments,
        string WorkingDirectory,
        TimeSpan Timeout);

    private sealed class FakeDependencyResolverProcess : IDependencyResolverProcess
    {
        public List<ResolverCall> Calls { get; } = [];

        public List<ResolverProcessResult> Results { get; } = [];

        public Exception? ResolveException { get; init; }

        public Exception? RunException { get; init; }

        public bool WriteInvalidUtf8 { get; init; }

        public string RawLock { get; init; } =
            "# uv generated header\n"
            + "runtime==1.2.3 \\\n"
            + "    --hash=sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n"
            + "test==2.4.0 \\\n"
            + "    --hash=sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\n";

        public string ResolveExecutable(string repositoryRoot)
        {
            if (ResolveException is not null)
            {
                throw ResolveException;
            }

            return Path.Combine(repositoryRoot, "fake-uv");
        }

        public ResolverProcessResult Run(
            string executable,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout)
        {
            if (RunException is not null)
            {
                throw RunException;
            }

            var copiedArguments = arguments.ToArray();
            Calls.Add(new ResolverCall(executable, copiedArguments, workingDirectory, timeout));
            if (copiedArguments.Length > 0 && copiedArguments[0] == "pip")
            {
                var outputIndex = Array.IndexOf(copiedArguments, "--output-file") + 1;
                if (WriteInvalidUtf8)
                {
                    File.WriteAllBytes(copiedArguments[outputIndex], [0xff]);
                }
                else
                {
                    File.WriteAllText(
                        copiedArguments[outputIndex],
                        RawLock,
                        new UTF8Encoding(false));
                }
            }

            if (Results.Count > 0)
            {
                var result = Results[0];
                Results.RemoveAt(0);
                return result;
            }

            return copiedArguments.Length == 1 && copiedArguments[0] == "--version"
                ? new ResolverProcessResult(0, "uv 0.11.33\n", string.Empty)
                : new ResolverProcessResult(0, string.Empty, string.Empty);
        }
    }

    private static string ResolveRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "VERSION"))
                && Directory.Exists(Path.Combine(directory.FullName, "native")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
