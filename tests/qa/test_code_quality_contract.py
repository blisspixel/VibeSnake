from pathlib import Path
import json
import re
import xml.etree.ElementTree as ET

from ruamel.yaml import YAML


REPOSITORY_ROOT = Path(__file__).resolve().parents[2]
FULL_COMMIT_SHA = re.compile(r"^[0-9a-f]{40}$")
RELEASE_TAG = re.compile(r"^v\d+(?:\.\d+){1,2}$")
ACTION_REFERENCE = re.compile(r"^\s*(?:-\s*)?uses:\s*([^\s@]+)@([^\s#]+)\s*(?:#\s*(\S+))?\s*$")


def workflow_paths() -> list[Path]:
    workflows = REPOSITORY_ROOT / ".github" / "workflows"
    return sorted((*workflows.glob("*.yml"), *workflows.glob("*.yaml")))


def load_workflow(path: Path) -> dict[str, object]:
    loaded = YAML(typ="base", pure=True).load(path.read_text(encoding="utf-8"))
    assert isinstance(loaded, dict), path
    return loaded


def test_dotnet_quality_contract_is_explicit_and_stable() -> None:
    root = ET.parse(REPOSITORY_ROOT / "Directory.Build.props").getroot()
    properties = {child.tag: (child.text or "").strip() for group in root.findall("PropertyGroup") for child in group}

    assert properties["LangVersion"] == "14.0"
    assert properties["Nullable"] == "enable"
    assert properties["AnalysisLevel"] == "10.0-recommended"
    assert properties["EnforceCodeStyleInBuild"] == "true"
    assert properties["TreatWarningsAsErrors"] == "true"
    assert properties["Deterministic"] == "true"
    assert properties["RestorePackagesWithLockFile"] == "true"
    assert properties["NuGetAudit"] == "true"
    assert properties["NuGetAuditMode"] == "all"
    assert properties["NuGetAuditLevel"] == "low"

    global_config = json.loads((REPOSITORY_ROOT / "global.json").read_text(encoding="utf-8"))
    toolchain = json.loads((REPOSITORY_ROOT / "native" / "toolchain.json").read_text(encoding="utf-8"))
    assert global_config["sdk"]["version"] == "10.0.404"
    assert global_config["sdk"]["rollForward"] == "disable"
    assert global_config["sdk"]["allowPrerelease"] is False
    assert toolchain["dotnetSdk"]["version"] == global_config["sdk"]["version"]

    workflow = (REPOSITORY_ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
    assert workflow.count("dotnet-version: 10.0.404") == 6
    validator_installs = re.findall(
        r"python -m pip install --require-hashes --only-binary=:all:\s+-r requirements-ci\.lock",
        workflow,
    )
    assert len(validator_installs) == 1
    native_rules_job = workflow.split("  native-rules:", 1)[1].split("  godot-smoke:", 1)[0]
    assert "Set up Python for remaining Agent Host package validation" not in native_rules_job
    assert "python-version:" not in native_rules_job
    assert "pip install" not in native_rules_job
    assert "validate_agent_plugin.py" not in workflow
    assert "validate_agent_host_package.py" not in workflow
    host_packager = (REPOSITORY_ROOT / "scripts" / "package_agent_host.ps1").read_text(encoding="utf-8")
    assert "-- host-package " in host_packager
    assert "validate_agent_host_package.py" not in host_packager
    assert "python " not in host_packager
    assert "dotnet restore native/tools/RepositoryChecks/RepositoryChecks.csproj --locked-mode" in workflow
    assert "RepositoryChecks/RepositoryChecks.csproj --configuration Release --no-restore -- plugin" in workflow
    for script_name in ("write_dependency_inventory.ps1", "inspect_native_artifact.ps1"):
        script = (REPOSITORY_ROOT / "scripts" / script_name).read_text(encoding="utf-8")
        assert "dotnet --version" in script
        assert "does not match pinned SDK" in script

    inventory_script = (REPOSITORY_ROOT / "scripts" / "write_dependency_inventory.ps1").read_text(encoding="utf-8")
    committed_lock_paths = {
        path.relative_to(REPOSITORY_ROOT).as_posix()
        for path in REPOSITORY_ROOT.rglob("packages.lock.json")
        if not {".tools", "TestResults"}.intersection(path.relative_to(REPOSITORY_ROOT).parts)
    }
    assert len(committed_lock_paths) == 11
    for lock_path in committed_lock_paths:
        assert f'"{lock_path}"' in inventory_script

    native_test_script = (REPOSITORY_ROOT / "scripts" / "test_native.ps1").read_text(encoding="utf-8")
    assert "@($dependencyInventory.sources).Count -ne 13" in native_test_script

    host_project = ET.parse(
        REPOSITORY_ROOT / "native" / "tools" / "VibeSnake.AgentHost" / "VibeSnake.AgentHost.csproj"
    ).getroot()
    packages = {
        reference.attrib["Include"]: reference.attrib["Version"]
        for reference in host_project.findall(".//PackageReference")
    }
    assert packages["Microsoft.Extensions.Hosting"] == "10.0.11"
    assert packages["Microsoft.Extensions.Caching.Abstractions"] == "10.0.11"


def test_root_editorconfig_enforces_portable_text_and_csharp_formatting() -> None:
    editorconfig = (REPOSITORY_ROOT / ".editorconfig").read_text(encoding="utf-8")

    for required in (
        "root = true",
        "charset = utf-8",
        "end_of_line = lf",
        "insert_final_newline = true",
        "trim_trailing_whitespace = true",
        "csharp_prefer_braces = true:warning",
        "dotnet_diagnostic.IDE0055.severity = warning",
    ):
        assert required in editorconfig


def test_every_external_github_action_uses_a_full_commit_sha() -> None:
    references: list[tuple[Path, int, str, str, str | None]] = []
    malformed: list[str] = []
    for workflow in workflow_paths():
        for line_number, line in enumerate(
            workflow.read_text(encoding="utf-8").splitlines(),
            start=1,
        ):
            if re.match(r"^\s*(?:-\s*)?uses:", line) is None:
                continue
            match = ACTION_REFERENCE.fullmatch(line)
            if match is None:
                malformed.append(f"{workflow.relative_to(REPOSITORY_ROOT)}:{line_number} {line.strip()}")
                continue
            if not match.group(1).startswith(("./", "docker://")):
                references.append((workflow, line_number, match.group(1), match.group(2), match.group(3)))

    assert malformed == []
    assert references
    invalid_references = [
        f"{path.relative_to(REPOSITORY_ROOT)}:{line_number} {action}@{reference}"
        for path, line_number, action, reference, _tag in references
        if FULL_COMMIT_SHA.fullmatch(reference) is None
    ]
    invalid_tag_comments = [
        f"{path.relative_to(REPOSITORY_ROOT)}:{line_number} {action}@{reference}"
        for path, line_number, action, reference, tag in references
        if tag is None or RELEASE_TAG.fullmatch(tag) is None
    ]
    unapproved_actions = [
        f"{path.relative_to(REPOSITORY_ROOT)}:{line_number} {action}"
        for path, line_number, action, _reference, _tag in references
        if not action.startswith("actions/")
    ]
    assert invalid_references == []
    assert invalid_tag_comments == []
    assert unapproved_actions == []


def test_workflows_default_to_read_only_and_elevate_permissions_per_job() -> None:
    for path in workflow_paths():
        workflow = load_workflow(path)
        assert workflow.get("permissions") == {"contents": "read"}, path
        triggers = workflow.get("on")
        assert isinstance(triggers, dict), path
        assert "pull_request_target" not in triggers, path

        jobs = workflow.get("jobs")
        assert isinstance(jobs, dict), path
        for job_name, job in jobs.items():
            assert isinstance(job, dict), f"{path}:{job_name}"
            permissions = job.get("permissions")
            if permissions is None:
                continue
            assert isinstance(permissions, dict), f"{path}:{job_name}"
            assert set(permissions.values()) <= {"read", "write", "none"}, f"{path}:{job_name}"
            if "write" in permissions.values():
                steps = job.get("steps")
                assert isinstance(steps, list), f"{path}:{job_name}"
                checkouts = [
                    step
                    for step in steps
                    if isinstance(step, dict) and step.get("uses", "").startswith("actions/checkout@")
                ]
                if path.name == "player-build.yml" and job_name == "publish":
                    # Release notes read qualified source without persisting the
                    # job's write-capable credential in the checkout.
                    assert len(checkouts) == 1
                    assert checkouts[0]["with"]["ref"] == "${{ github.event.workflow_run.head_sha }}"
                    assert checkouts[0]["with"]["persist-credentials"] == "false"
                else:
                    assert not checkouts, f"{path}:{job_name}"


def test_dependency_automation_is_bounded_and_covers_every_package_ecosystem() -> None:
    # This test covers committed ecosystem configuration. Live GitHub alert and
    # security-update settings are verified separately by the release checklist.
    config_path = REPOSITORY_ROOT / ".github" / "dependabot.yml"
    config = YAML(typ="safe", pure=True).load(config_path.read_text(encoding="utf-8"))

    assert config["version"] == 2
    updates = config["updates"]
    actual = {(entry["package-ecosystem"], entry["directory"]) for entry in updates}
    assert actual == {
        ("github-actions", "/"),
        ("nuget", "/game"),
        ("nuget", "/native"),
        ("pip", "/"),
    }
    for entry in updates:
        assert entry["schedule"]["interval"] == "monthly"
        assert entry["open-pull-requests-limit"] == 0


def test_ci_runs_the_documented_quality_and_dependency_gates() -> None:
    workflow = (REPOSITORY_ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
    parsed = load_workflow(REPOSITORY_ROOT / ".github" / "workflows" / "ci.yml")
    assert parsed["jobs"]["native-rules"]["timeout-minutes"] == "30"
    assert parsed["jobs"]["godot-smoke"]["timeout-minutes"] == "50"

    for required in (
        "python -m ruff check src tests scripts",
        "python -m ruff format --check src tests scripts",
        "python -m pytest --cov=vibesnake",
        "python -m pip_audit --strict --disable-pip --require-hashes --requirement requirements-ci.lock",
        "python -m pip_audit --strict --disable-pip --require-hashes --requirement requirements-runtime.lock",
        "dotnet restore native/VibeSnake.slnx --locked-mode",
        "dotnet build native/VibeSnake.slnx --configuration Release --no-restore",
        "dotnet format native/VibeSnake.slnx --verify-no-changes --no-restore",
        "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj",
        "./scripts/test_native_coverage.ps1",
        "./scripts/package_agent_plugin.ps1 -OutputRoot TestResults/agent-plugin -Force",
        "./scripts/package_agent_host.ps1 -OutputRoot TestResults/agent-host -Force",
        "VIBESNAKE_AGENT_PLUGIN_ROOT:",
        "VIBESNAKE_AGENT_HOST_ROOT:",
        "--configuration Release --no-restore -- interop .",
    ):
        assert required in workflow

    assert "python scripts/check_docs.py" not in workflow
    assert "python scripts/check_product_version.py" not in workflow
    assert "python scripts/check_source_policy.py" not in workflow
    assert "python scripts/check_candidate_freeze.py" not in workflow
    assert "python scripts/check_release_materials.py" not in workflow
    assert "python scripts/check_release_rehearsal.py" not in workflow
    assert "python scripts/check_stable_promotion.py" not in workflow
    assert "python scripts/check_agent_interop.py" not in workflow
    assert "python -m vibesnake.qa.shared_achievement_candidate_traces" not in workflow
    assert "python -m vibesnake.qa.shared_last_stand_traces" not in workflow
    assert "python -m vibesnake.qa.shared_phase_shift_traces" not in workflow
    assert "shared_power_traces" not in workflow
    assert "shared_remaining_power_traces" not in workflow
    assert "shared_rule_traces" not in workflow
    assert "vibesnake.qa.shared_traces" not in workflow
    assert (
        "--configuration Release --no-restore -- manual-matrix-write\n"
        "          TestResults/manual-product-matrix/manual_product_matrix_handoff.json ." in workflow
    )
    assert (
        "--configuration Release --no-restore -- external-validation-write\n"
        "          TestResults/external-validation/external_validation_handoff.json ." in workflow
    )
    assert "python scripts/check_manual_product_matrix.py" not in workflow
    assert "python scripts/check_external_validation.py" not in workflow
    assert "python scripts/check_release_matrix.py" not in workflow
    assert "python scripts/assemble_unsigned_preview.py" not in workflow
    assert "python scripts/content_packs.py" not in workflow
    assert "python scripts/assemble_radio_pack.py" not in workflow
    assert "python scripts/check_agent_interop_upstream.py" not in workflow
    assert "--configuration Release --no-restore -- unsigned-preview" in workflow
    assert "--configuration Release --no-restore -- radio-pack" in workflow
    assert (
        "--configuration Release --no-restore -- materials-write\n"
        "          TestResults/release-materials/release_materials_handoff.json ." in workflow
    )
    assert "TestResults/release-materials/release_materials_handoff.json" in workflow
    assert (
        "--configuration Release --no-restore -- rehearsal-write\n"
        "          TestResults/release-rehearsal/release_rehearsal_handoff.json ." in workflow
    )
    assert "TestResults/release-rehearsal/release_rehearsal_handoff.json" in workflow
    assert (
        "--configuration Release --no-restore -- stable-write\n"
        "          TestResults/stable-promotion/stable_promotion_handoff.json ." in workflow
    )
    assert "TestResults/stable-promotion/stable_promotion_handoff.json" in workflow
    assert "--configuration Release --no-restore -- achievement-candidates ." in workflow
    assert "--configuration Release --no-restore -- last-stand ." in workflow
    assert "--configuration Release --no-restore -- phase-shift ." in workflow
    assert "--configuration Release --no-restore -- shield ." in workflow
    assert "--configuration Release --no-restore -- remaining-powers ." in workflow
    assert "--configuration Release --no-restore -- core-rules ." in workflow
    assert "--configuration Release --no-restore -- movement ." in workflow
    assert "--configuration Release --no-restore -- knowledge ." in workflow

    pre_commit = (REPOSITORY_ROOT / ".pre-commit-config.yaml").read_text(encoding="utf-8")
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- docs ." in pre_commit
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- source ." in pre_commit
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- manual-matrix ." in pre_commit
    assert (
        "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- external-validation ."
        in pre_commit
    )
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- materials ." in pre_commit
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- rehearsal ." in pre_commit
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- stable ." in pre_commit
    assert (
        "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj "
        "-- achievement-candidates ." in pre_commit
    )
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- last-stand ." in pre_commit
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- phase-shift ." in pre_commit
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- shield ." in pre_commit
    assert (
        "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- remaining-powers ." in pre_commit
    )
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- core-rules ." in pre_commit
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- movement ." in pre_commit
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- knowledge ." in pre_commit
    assert "dotnet run --project native/tools/RepositoryChecks/RepositoryChecks.csproj -- interop ." in pre_commit
    assert "python scripts/check_docs.py" not in pre_commit
    assert "python scripts/check_source_policy.py" not in pre_commit
    assert "python scripts/check_manual_product_matrix.py" not in pre_commit
    assert "python scripts/check_external_validation.py" not in pre_commit
    assert "python scripts/check_release_materials.py" not in pre_commit
    assert "python scripts/check_release_rehearsal.py" not in pre_commit
    assert "python scripts/check_stable_promotion.py" not in pre_commit
    assert "python -m vibesnake.qa.shared_achievement_candidate_traces" not in pre_commit
    assert "python -m vibesnake.qa.shared_last_stand_traces" not in pre_commit
    assert "python -m vibesnake.qa.shared_phase_shift_traces" not in pre_commit
    assert "shared_power_traces" not in pre_commit
    assert "shared_remaining_power_traces" not in pre_commit
    assert "shared_rule_traces" not in pre_commit
    assert "vibesnake.qa.shared_traces" not in pre_commit
    assert "generate_agent_knowledge.py" not in workflow
    assert "generate_agent_knowledge.py" not in pre_commit

    assert not (REPOSITORY_ROOT / "src" / "vibesnake" / "qa" / "shared_achievement_candidate_traces.py").exists()
    assert not (REPOSITORY_ROOT / "tests" / "qa" / "test_shared_achievement_candidate_traces.py").exists()
    assert not (REPOSITORY_ROOT / "src" / "vibesnake" / "qa" / "shared_last_stand_traces.py").exists()
    assert not (REPOSITORY_ROOT / "tests" / "qa" / "test_shared_last_stand_traces.py").exists()
    assert not (REPOSITORY_ROOT / "src" / "vibesnake" / "qa" / "shared_phase_shift_traces.py").exists()
    assert not (REPOSITORY_ROOT / "tests" / "qa" / "test_shared_phase_shift_traces.py").exists()
    assert not (REPOSITORY_ROOT / "src" / "vibesnake" / "qa" / "shared_power_traces.py").exists()
    assert not (REPOSITORY_ROOT / "tests" / "qa" / "test_shared_power_traces.py").exists()
    assert not (REPOSITORY_ROOT / "src" / "vibesnake" / "qa" / "shared_remaining_power_traces.py").exists()
    assert not (REPOSITORY_ROOT / "tests" / "qa" / "test_shared_remaining_power_traces.py").exists()
    assert not (REPOSITORY_ROOT / "src" / "vibesnake" / "qa" / "shared_rule_traces.py").exists()
    assert not (REPOSITORY_ROOT / "tests" / "qa" / "test_shared_rule_traces.py").exists()
    assert not (REPOSITORY_ROOT / "src" / "vibesnake" / "qa" / "shared_traces.py").exists()
    assert not (REPOSITORY_ROOT / "tests" / "qa" / "test_shared_traces.py").exists()
    assert not (REPOSITORY_ROOT / "scripts" / "generate_agent_knowledge.py").exists()
    assert not (REPOSITORY_ROOT / "tests" / "qa" / "test_agent_knowledge.py").exists()
    assert not (REPOSITORY_ROOT / "scripts" / "check_manual_product_matrix.py").exists()
    assert not (REPOSITORY_ROOT / "tests" / "qa" / "test_manual_product_matrix.py").exists()
    assert not (REPOSITORY_ROOT / "scripts" / "check_external_validation.py").exists()
    assert not (REPOSITORY_ROOT / "tests" / "qa" / "test_external_validation.py").exists()
    fixture_tool = (
        REPOSITORY_ROOT / "native" / "tools" / "RepositoryChecks" / "AchievementCandidateFixtureCheck.cs"
    ).read_text(encoding="utf-8")
    last_stand_fixture_tool = (
        REPOSITORY_ROOT / "native" / "tools" / "RepositoryChecks" / "LastStandFixtureCheck.cs"
    ).read_text(encoding="utf-8")
    phase_shift_fixture_tool = (
        REPOSITORY_ROOT / "native" / "tools" / "RepositoryChecks" / "PhaseShiftFixtureCheck.cs"
    ).read_text(encoding="utf-8")
    phase_shift_parity_test = (
        REPOSITORY_ROOT / "native" / "tests" / "VibeSnake.Rules.Tests" / "SharedPhaseShiftTraceParityTests.cs"
    ).read_text(encoding="utf-8")
    shield_fixture_tool = (
        REPOSITORY_ROOT / "native" / "tools" / "RepositoryChecks" / "ShieldFixtureCheck.cs"
    ).read_text(encoding="utf-8")
    shield_parity_test = (
        REPOSITORY_ROOT / "native" / "tests" / "VibeSnake.Rules.Tests" / "SharedShieldTraceParityTests.cs"
    ).read_text(encoding="utf-8")
    remaining_powers_fixture_tool = (
        REPOSITORY_ROOT / "native" / "tools" / "RepositoryChecks" / "RemainingPowersFixtureCheck.cs"
    ).read_text(encoding="utf-8")
    remaining_powers_parity_test = (
        REPOSITORY_ROOT / "native" / "tests" / "VibeSnake.Rules.Tests" / "SharedRemainingPowerTraceParityTests.cs"
    ).read_text(encoding="utf-8")
    core_rules_fixture_tool = (
        REPOSITORY_ROOT / "native" / "tools" / "RepositoryChecks" / "CoreRulesFixtureCheck.cs"
    ).read_text(encoding="utf-8")
    core_rules_parity_test = (
        REPOSITORY_ROOT / "native" / "tests" / "VibeSnake.Rules.Tests" / "SharedRuleTraceParityTests.cs"
    ).read_text(encoding="utf-8")
    repository_checks_project = (
        REPOSITORY_ROOT / "native" / "tools" / "RepositoryChecks" / "RepositoryChecks.csproj"
    ).read_text(encoding="utf-8")
    assert "SnakeRun" not in fixture_tool
    assert "VibeSnake.Rules" not in fixture_tool
    assert "SnakeRun" not in last_stand_fixture_tool
    assert "VibeSnake.Rules" not in last_stand_fixture_tool
    assert "SnakeRun" not in phase_shift_fixture_tool
    assert "VibeSnake.Rules" not in phase_shift_fixture_tool
    assert "PhaseShiftFixtureCheck" not in phase_shift_parity_test
    assert "SnakeRun" not in shield_fixture_tool
    assert "VibeSnake.Rules" not in shield_fixture_tool
    assert "ShieldFixtureCheck" not in shield_parity_test
    assert "SnakeRun" not in remaining_powers_fixture_tool
    assert "VibeSnake.Rules" not in remaining_powers_fixture_tool
    assert "RemainingPowersFixtureCheck" not in remaining_powers_parity_test
    assert "SnakeRun" not in core_rules_fixture_tool
    assert "VibeSnake.Rules" not in core_rules_fixture_tool
    for forbidden_core_rules_dependency in (
        "RunConfig",
        "RulesetId",
        "RulesVersion",
        "Direction.",
        "System.Random",
        "Random.",
        "Pcg32",
        "ScoreManager",
    ):
        assert forbidden_core_rules_dependency not in core_rules_fixture_tool
    assert re.search(r"(?<![A-Za-z0-9_])File\.", core_rules_fixture_tool) is None
    assert "CoreRulesFixtureCheck" not in core_rules_parity_test
    assert "src\\VibeSnake.Rules" not in repository_checks_project
    assert "src/VibeSnake.Rules" not in repository_checks_project

    complete = parsed["jobs"]["ci-complete"]
    assert complete["name"] == "CI complete"
    assert complete["if"] == "always()"
    assert complete["needs"] == ["quality", "native-rules", "godot-smoke", "release-matrix"]
    assert complete["timeout-minutes"] == "2"
    assert '[[ "${result}" == "success" ]]' in workflow


def test_agent_interoperability_drift_workflow_is_bounded_and_required() -> None:
    path = REPOSITORY_ROOT / ".github" / "workflows" / "agent-interop-drift.yml"
    workflow = load_workflow(path)

    assert workflow["permissions"] == {"contents": "read"}
    assert workflow["on"] == {
        "schedule": [{"cron": "17 13 * * 1"}],
        "workflow_dispatch": "",
    }
    job = workflow["jobs"]["upstream-drift"]
    assert job["runs-on"] == "ubuntu-26.04"
    assert job["timeout-minutes"] == "5"
    raw = path.read_text(encoding="utf-8")
    assert "dotnet restore native/tools/RepositoryChecks/RepositoryChecks.csproj\n          --locked-mode" in raw
    assert "--configuration Release --no-restore -- interop ." in raw
    assert "--configuration Release --no-restore -- interop-upstream ." in raw
    assert "actions/setup-python" not in raw
    assert "python scripts/check_agent_interop_upstream.py" not in raw
    assert "python scripts/check_agent_interop.py" not in raw


def test_immutable_source_release_uses_only_a_successful_ci_revision() -> None:
    path = REPOSITORY_ROOT / ".github" / "workflows" / "player-build.yml"
    workflow = load_workflow(path)
    triggers = workflow["on"]
    assert isinstance(triggers, dict)
    assert "push" not in triggers
    assert "workflow_dispatch" not in triggers
    assert triggers["workflow_run"] == {
        "workflows": ["CI"],
        "types": ["completed"],
        "branches": ["main"],
    }

    raw = path.read_text(encoding="utf-8")
    assert "github.event.workflow_run.conclusion == 'success'" in raw
    assert "github.event.workflow_run.event == 'push'" in raw
    assert "github.event.workflow_run.head_repository.full_name == github.repository" in raw
    assert "ref: ${{ github.event.workflow_run.head_sha }}" in raw
    assert "python -m pip install --require-hashes --only-binary=:all: -r requirements-ci.lock" in raw
    assert "python -m build --no-isolation" in raw
    assert "**Native source player**" in raw
    assert ".\\\\play.ps1" in raw
    assert "./play.sh" in raw
    assert "**Frozen Python reference**" in raw
    assert "vibesnake update" not in raw
    assert 'bash scripts/publish_source_release.sh dist "${NOTES}"' in raw
    publisher = (REPOSITORY_ROOT / "scripts" / "publish_source_release.sh").read_text(encoding="utf-8")
    assert 'tag="player-${GITHUB_RUN_ID}-${GITHUB_RUN_ATTEMPT}"' in publisher
    assert "verify_tag\n" in publisher
    assert '-f target_commitish="$QUALIFIED_SHA"' in publisher
    assert ".immutable == true" in publisher
    assert "sha256sum --check SHA256SUMS.txt" in publisher
    assert "force=true" not in publisher
    assert "--method DELETE" not in publisher
    assert "release delete" not in publisher
    assert workflow["jobs"]["publish"]["permissions"] == {
        "actions": "read",
        "contents": "write",
    }
    publish = workflow["jobs"]["publish"]
    assert publish["needs"] == "package"
    assert publish["if"] == "needs.package.result == 'success'"
    publish_steps = publish["steps"]
    qualified_checkouts = [
        index for index, step in enumerate(publish_steps) if step.get("uses", "").startswith("actions/checkout@")
    ]
    assert len(qualified_checkouts) == 1
    checkout_index = qualified_checkouts[0]
    qualified_revision = "${{ github.event.workflow_run.head_sha }}"
    assert publish_steps[checkout_index]["with"]["ref"] == qualified_revision
    changelog_steps = [index for index, step in enumerate(publish_steps) if "CHANGELOG.md" in step.get("run", "")]
    assert changelog_steps, "Release notes must include the qualified source changelog."
    for index in changelog_steps:
        assert checkout_index < index, "Qualified source must exist before release notes read it."
        assert publish_steps[index]["env"]["QUALIFIED_SHA"] == qualified_revision
    assert "pip install --upgrade" not in raw
