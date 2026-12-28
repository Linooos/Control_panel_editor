using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using WinControlBar.App.Drafting;

internal static class Program
{
    private static int _passed;
    private static int _failed;
    private static string _baseDir = "";
    private static readonly List<string> _junctionLinks = new();

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Length > 0 && args[0] == "--worker")
            return RunWorker(args);
        _baseDir = Path.Combine(Path.GetTempPath(), "wcb-v4-draft-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_baseDir);
        try
        {
            RunRootAndLayout();
            RunCreateReadList();
            RunUpdateAndLifecycle();
            RunInvalidEnvelopes();
            RunLimits();
            RunPathSafetyAndReparse();
            RunLegacyIsolation();
            RunCorruption();
            RunSecurityShape();
            RunConcurrency();
        }
        finally
        {
            CleanupWorkspace();
        }
        Console.WriteLine($"SUMMARY: {_passed} passed, {_failed} failed, {_passed + _failed} total");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunRootAndLayout()
    {
        Run("root.default_isolated_and_limits", () =>
        {
            string expected = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinControlBarDeck",
                "control-group-drafts-v4");
            Check(Path.IsPathFullyQualified(ControlGroupDraftStore.DefaultRoot), "default root fully qualified");
            Check(string.Equals(ControlGroupDraftStore.DefaultRoot, expected, StringComparison.OrdinalIgnoreCase),
                "default root location");
            Check(!ControlGroupDraftStore.DefaultRoot.Contains("authoring", StringComparison.OrdinalIgnoreCase),
                "default root not legacy authoring");
            Check(ControlGroupDraftStore.MaxEnvelopeBytes == 64 * 1024, "64 KiB envelope limit");
            Check(ControlGroupDraftStore.MaxDraftsTotal == 64, "64 drafts total");
            Check(ControlGroupDraftStore.DraftSchemaVersion == 1, "draft schema version 1");
        });

        Run("root.creates_dedicated_layout", () =>
        {
            string root = Root("layout");
            var store = new ControlGroupDraftStore(root);
            Check(Directory.Exists(root), "root created");
            Check(Directory.Exists(Path.Combine(root, "drafts")), "drafts dir");
            Check(Directory.Exists(Path.Combine(root, "tmp")), "tmp dir");
            Check(!Directory.Exists(Path.Combine(root, "authoring")), "no legacy dir");
            Check(Directory.GetFileSystemEntries(root).Length == 2, "only drafts/tmp under root");
            Check(string.Equals(store.RootPath, Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase),
                "RootPath normalized");
        });

        Run("root.rejects_legacy_and_unsafe_roots", () =>
        {
            string[] bad =
            {
                Path.Combine(_baseDir, "WinControlBarDeck", "authoring"),
                Path.Combine(_baseDir, "WinControlBarDeck", "authoring", "nested"),
                Path.Combine(_baseDir, "authoring"),
                "relative-root",
                @"\\server\share\decks",
                Path.GetPathRoot(_baseDir)!,
            };
            foreach (string candidate in bad)
                ExpectStoreCode("invalid_root", () => new ControlGroupDraftStore(candidate));
            Check(!Directory.Exists(Path.Combine(_baseDir, "WinControlBarDeck", "authoring")),
                "rejected root not created");
        });
    }

    private static void RunCreateReadList()
    {
        Run("create.slider_roundtrip_and_canonical_storage", () =>
        {
            string root = Root("create-slider");
            var store = new ControlGroupDraftStore(root);
            DateTimeOffset stamp = Utc(2026, 12, 27, 10, 0, 0);
            var record = store.CreateDraft(Json(ValidDraft()), stamp);
            Check(record.Envelope.DraftSchemaVersion == 1, "schema");
            Check(record.Envelope.Id == "fan", "id");
            Check(record.Envelope.Title == "风扇控制", "title");
            Check(record.Envelope.Template == "v4.slider_row", "template");
            Check(record.Envelope.Items.Count == 1, "item count");
            Check(record.Envelope.Items[0].Props.Min == 0 && record.Envelope.Items[0].Props.Value == 40,
                "slider props");
            Check(record.Status == ControlDraftStatus.Draft, "draft status");
            Check(record.Validation is null, "unvalidated create");
            Check(record.UpdatedAt == stamp, "injected time");
            Check(IsSha256(record.BaseSha256), "sha format");

            string envelopePath = DraftPath(root, "fan", "envelope.json");
            string metaPath = DraftPath(root, "fan", "meta.json");
            Check(File.Exists(envelopePath) && File.Exists(metaPath), "files exist");
            byte[] envelopeBytes = File.ReadAllBytes(envelopePath);
            Check(record.BaseSha256 == Sha256Hex(envelopeBytes), "base sha equals stored canonical bytes");
            string stored = Encoding.UTF8.GetString(envelopeBytes);
            Check(!stored.Contains("stateRev", StringComparison.Ordinal), "no stateRev stored");
            Check(!stored.Contains("ackOpId", StringComparison.Ordinal), "no ackOpId stored");

            var read = store.ReadDraft("fan");
            Check(read.BaseSha256 == record.BaseSha256, "read sha");
            Check(read.Envelope.Title == "风扇控制" && read.Envelope.Items[0].Props.Unit == "%", "read envelope");
            Check(read.Status == ControlDraftStatus.Draft && read.Validation is null, "read metadata");
            var list = store.ListDrafts();
            Check(list.Count == 1 && list[0].Envelope.Id == "fan", "list one");
        });

        Run("create.complex_all_props_roundtrip", () =>
        {
            string root = Root("create-complex");
            var store = new ControlGroupDraftStore(root);
            var draft = ValidDraft(items: new JsonArray(
                SliderItem(),
                IconItem(),
                TrailingItem(new JsonObject
                {
                    ["mode"] = "toggle",
                    ["checked"] = true,
                    ["glyph"] = "\ue777",
                    ["enabled"] = true,
                }),
                TextItem("value", "value", "Line1\nLine2", "value", 2)));
            var record = store.CreateDraft(Json(draft));
            Check(record.Envelope.Items.Count == 4, "4 items");
            Check(record.Envelope.Items[1].Props.Glyph == "\ue9ca", "icon glyph");
            Check(record.Envelope.Items[2].Props.Checked == true, "trailing checked");
            Check(record.Envelope.Items[3].Props.Text == "Line1\nLine2", "multiline text");
            Check(record.Envelope.Items[3].Props.MaxLines == 2, "maxLines");
            var reread = store.ReadDraft("fan");
            Check(reread.BaseSha256 == record.BaseSha256, "complex roundtrip sha");
            Check(reread.Envelope.Items[2].Props.EffectiveMoreEnabled, "trailing defaults");
        });

        Run("create.spacer_roundtrip", () =>
        {
            string root = Root("create-spacer");
            var store = new ControlGroupDraftStore(root);
            var spacer = new JsonObject
            {
                ["id"] = "gap",
                ["slot"] = "spacer",
                ["kind"] = "v4.spacer",
                ["props"] = new JsonObject { ["width"] = 0, ["grow"] = true },
            };
            var record = store.CreateDraft(Json(ValidDraft(items: new JsonArray(SliderItem(), spacer))));
            Check(record.Envelope.Items.Count == 2, "spacer draft item count");
            Check(record.Envelope.Items[1].Kind == "v4.spacer" && record.Envelope.Items[1].Slot == "spacer",
                "spacer identity");
            Check(record.Envelope.Items[1].Props.Width == 0 && record.Envelope.Items[1].Props.Grow == true,
                "spacer props roundtrip");
            var reread = store.ReadDraft("fan");
            Check(reread.Envelope.Items[1].Props.EffectiveGrow && reread.Envelope.Items[1].Props.EffectiveWidth == 0,
                "spacer defaults after restart");
            Check(store.ValidateDraft("fan").Ok, "spacer draft validates");
        });

        Run("create.list_sorted_and_empty_store", () =>
        {
            string root = Root("create-list");
            var store = new ControlGroupDraftStore(root);
            Check(store.ListDrafts().Count == 0, "empty list");
            store.CreateDraft(Json(ValidDraft(id: "zeta")));
            store.CreateDraft(Json(ValidDraft(id: "alpha")));
            store.CreateDraft(Json(ValidDraft(id: "mid")));
            var list = store.ListDrafts();
            Check(string.Join(",", list.Select(x => x.Envelope.Id)) == "alpha,mid,zeta", "sorted ids");
            Check(list.All(x => x.Status == ControlDraftStatus.Draft && x.Validation is null), "list metadata");
        });

        Run("create.duplicate_id_rejected_unchanged", () =>
        {
            string root = Root("create-duplicate");
            var store = new ControlGroupDraftStore(root);
            var first = store.CreateDraft(Json(ValidDraft()));
            byte[] env = File.ReadAllBytes(DraftPath(root, "fan", "envelope.json"));
            byte[] meta = File.ReadAllBytes(DraftPath(root, "fan", "meta.json"));
            ExpectStoreCode("draft_exists", () => store.CreateDraft(Json(ValidDraft(title: "Other"))));
            Check(File.ReadAllBytes(DraftPath(root, "fan", "envelope.json")).SequenceEqual(env), "env unchanged");
            Check(File.ReadAllBytes(DraftPath(root, "fan", "meta.json")).SequenceEqual(meta), "meta unchanged");
            Check(store.ReadDraft("fan").BaseSha256 == first.BaseSha256, "record unchanged");
        });

        Run("create.canonical_hash_independent_of_whitespace", () =>
        {
            string raw = Json(ValidDraft());
            var a = new ControlGroupDraftStore(Root("canon-a")).CreateDraft(raw);
            var b = new ControlGroupDraftStore(Root("canon-b")).CreateDraft(" \r\n\t" + raw + "\n ");
            Check(a.BaseSha256 == b.BaseSha256, "same canonical sha");
            byte[] fileA = File.ReadAllBytes(DraftPath(Root("canon-a"), "fan", "envelope.json"));
            byte[] fileB = File.ReadAllBytes(DraftPath(Root("canon-b"), "fan", "envelope.json"));
            Check(fileA.SequenceEqual(fileB), "same canonical bytes");
        });

        Run("create.restart_reloads_from_disk", () =>
        {
            string root = Root("restart");
            var first = new ControlGroupDraftStore(root);
            var created = first.CreateDraft(Json(ValidDraft()), Utc(2026, 12, 27, 11, 0, 0));
            Check(first.ValidateDraft("fan", null, Utc(2026, 12, 27, 11, 1, 0)).Ok, "validate");
            var reviewed = first.RequestReview("fan", created.BaseSha256, Utc(2026, 12, 27, 11, 2, 0));
            var restarted = new ControlGroupDraftStore(root);
            var read = restarted.ReadDraft("fan");
            Check(read.BaseSha256 == reviewed.BaseSha256, "sha after restart");
            Check(read.Status == ControlDraftStatus.ReadyForReview, "status after restart");
            Check(read.Validation?.Ok == true, "validation after restart");
            Check(read.Envelope.Title == "风扇控制", "envelope after restart");
        });

        Run("create.different_roots_isolated", () =>
        {
            var a = new ControlGroupDraftStore(Root("isolated-a"));
            var b = new ControlGroupDraftStore(Root("isolated-b"));
            a.CreateDraft(Json(ValidDraft()));
            Check(a.ListDrafts().Count == 1 && b.ListDrafts().Count == 0, "isolated lists");
            ExpectStoreCode("draft_not_found", () => b.ReadDraft("fan"));
        });

        Run("read.not_found", () =>
        {
            var store = new ControlGroupDraftStore(Root("not-found"));
            ExpectStoreCode("draft_not_found", () => store.ReadDraft("missing"));
        });
    }

    private static void RunUpdateAndLifecycle()
    {
        Run("update.cas_mismatch_rejected_unchanged", () =>
        {
            string root = Root("update-cas");
            var store = new ControlGroupDraftStore(root);
            var record = store.CreateDraft(Json(ValidDraft()));
            byte[] env = File.ReadAllBytes(DraftPath(root, "fan", "envelope.json"));
            byte[] meta = File.ReadAllBytes(DraftPath(root, "fan", "meta.json"));
            ExpectStoreCode("base_sha_mismatch",
                () => store.UpdateDraft("fan", Json(ValidDraft(title: "Changed")), new string('0', 64)));
            Check(File.ReadAllBytes(DraftPath(root, "fan", "envelope.json")).SequenceEqual(env), "env unchanged");
            Check(File.ReadAllBytes(DraftPath(root, "fan", "meta.json")).SequenceEqual(meta), "meta unchanged");
            Check(store.ReadDraft("fan").BaseSha256 == record.BaseSha256, "hash unchanged");
        });

        Run("update.validation_failure_rejected_unchanged", () =>
        {
            string root = Root("update-invalid");
            var store = new ControlGroupDraftStore(root);
            var record = store.CreateDraft(Json(ValidDraft()));
            Check(store.ValidateDraft("fan").Ok, "validate baseline");
            byte[] env = File.ReadAllBytes(DraftPath(root, "fan", "envelope.json"));
            byte[] meta = File.ReadAllBytes(DraftPath(root, "fan", "meta.json"));
            ExpectValidation("invalid_text", "$.title",
                () => store.UpdateDraft("fan", Json(ValidDraft(title: "")), record.BaseSha256));
            ExpectValidation("unknown_template", "$.template",
                () => store.UpdateDraft("fan", Json(ValidDraft(template: "v4.evil")), record.BaseSha256));
            Check(File.ReadAllBytes(DraftPath(root, "fan", "envelope.json")).SequenceEqual(env), "env unchanged");
            Check(File.ReadAllBytes(DraftPath(root, "fan", "meta.json")).SequenceEqual(meta), "meta unchanged");
            var read = store.ReadDraft("fan");
            Check(read.Status == ControlDraftStatus.Draft && read.Validation?.Ok == true, "state unchanged");
        });

        Run("update.id_mismatch_rejected", () =>
        {
            string root = Root("update-id-mismatch");
            var store = new ControlGroupDraftStore(root);
            var record = store.CreateDraft(Json(ValidDraft()));
            byte[] meta = File.ReadAllBytes(DraftPath(root, "fan", "meta.json"));
            ExpectStoreCode("draft_id_mismatch",
                () => store.UpdateDraft("fan", Json(ValidDraft(id: "other")), record.BaseSha256));
            Check(File.ReadAllBytes(DraftPath(root, "fan", "meta.json")).SequenceEqual(meta), "meta unchanged");
        });

        Run("update.after_ready_returns_to_draft_and_clears_validation", () =>
        {
            string root = Root("update-lifecycle");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft()), Utc(2026, 12, 27, 12, 0, 0));
            Check(store.ValidateDraft("fan", created.BaseSha256).Ok, "validation before review");
            var ready = store.RequestReview("fan", created.BaseSha256, Utc(2026, 12, 27, 12, 1, 0));
            Check(ready.Status == ControlDraftStatus.ReadyForReview, "ready");
            Check(ready.Validation?.Ok == true, "ready keeps validation ok");

            var updated = store.UpdateDraft(
                "fan",
                Json(ValidDraft(title: "Updated draft")),
                ready.BaseSha256,
                Utc(2026, 12, 27, 12, 2, 0));
            Check(updated.Status == ControlDraftStatus.Draft, "update returns draft");
            Check(updated.Validation is null, "update clears validation");
            Check(updated.BaseSha256 != ready.BaseSha256, "new base hash");
            Check(updated.UpdatedAt == Utc(2026, 12, 27, 12, 2, 0), "new timestamp");
            ExpectStoreCode("validation_required", () => store.RequestReview("fan", updated.BaseSha256));
            var reread = store.ReadDraft("fan");
            Check(reread.Envelope.Title == "Updated draft", "title updated");
            Check(reread.Status == ControlDraftStatus.Draft && reread.Validation is null, "persisted cleared state");
        });

        Run("update.stale_base_after_success_rejected", () =>
        {
            string root = Root("update-stale");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft()));
            var updated = store.UpdateDraft("fan", Json(ValidDraft(title: "Next")), created.BaseSha256);
            byte[] env = File.ReadAllBytes(DraftPath(root, "fan", "envelope.json"));
            ExpectStoreCode("base_sha_mismatch",
                () => store.UpdateDraft("fan", Json(ValidDraft(title: "Stale")), created.BaseSha256));
            Check(store.ReadDraft("fan").BaseSha256 == updated.BaseSha256, "current hash kept");
            Check(File.ReadAllBytes(DraftPath(root, "fan", "envelope.json")).SequenceEqual(env), "file kept");
        });

        Run("validate.records_ok_and_optional_base", () =>
        {
            string root = Root("validate-ok");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft()));
            var validation = store.ValidateDraft("fan", null, Utc(2026, 12, 27, 13, 0, 0));
            Check(validation.Ok && validation.Code is null && validation.Path is null, "ok with no code/path");
            var read = store.ReadDraft("fan");
            Check(read.Status == ControlDraftStatus.Draft, "validate does not request review");
            Check(read.Validation?.Ok == true, "validation recorded");
            Check(read.UpdatedAt == Utc(2026, 12, 27, 13, 0, 0), "validation time recorded");
            Check(store.ValidateDraft("fan", created.BaseSha256).Ok, "correct base accepted");
            string meta = File.ReadAllText(DraftPath(root, "fan", "meta.json"));
            Check(meta.Contains("\"validation\":{\"ok\":true}", StringComparison.Ordinal), "sidecar validation ok");
        });

        Run("validate.base_mismatch_rejected_unchanged", () =>
        {
            string root = Root("validate-base");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft()));
            byte[] meta = File.ReadAllBytes(DraftPath(root, "fan", "meta.json"));
            ExpectStoreCode("base_sha_mismatch",
                () => store.ValidateDraft("fan", new string('f', 64)));
            Check(File.ReadAllBytes(DraftPath(root, "fan", "meta.json")).SequenceEqual(meta), "meta unchanged");
            Check(store.ReadDraft("fan").BaseSha256 == created.BaseSha256, "hash unchanged");
        });

        Run("request_review.requires_validation", () =>
        {
            string root = Root("review-unvalidated");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft()));
            byte[] meta = File.ReadAllBytes(DraftPath(root, "fan", "meta.json"));
            ExpectStoreCode("validation_required", () => store.RequestReview("fan", created.BaseSha256));
            Check(store.ReadDraft("fan").Status == ControlDraftStatus.Draft, "still draft");
            Check(File.ReadAllBytes(DraftPath(root, "fan", "meta.json")).SequenceEqual(meta), "meta unchanged");
        });

        Run("request_review.base_mismatch_rejected", () =>
        {
            string root = Root("review-base");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft()));
            store.ValidateDraft("fan");
            ExpectStoreCode("base_sha_mismatch",
                () => store.RequestReview("fan", new string('1', 64)));
            Check(store.ReadDraft("fan").Status == ControlDraftStatus.Draft, "still draft");
        });

        Run("request_review.success_sets_ready_for_review", () =>
        {
            string root = Root("review-ok");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft()));
            store.ValidateDraft("fan");
            DateTimeOffset reviewedAt = Utc(2026, 12, 27, 14, 0, 0);
            var ready = store.RequestReview("fan", created.BaseSha256, reviewedAt);
            Check(ready.Status == ControlDraftStatus.ReadyForReview, "ready status");
            Check(ready.Validation?.Ok == true, "ready validation");
            Check(ready.UpdatedAt == reviewedAt, "ready time");
            var read = store.ReadDraft("fan");
            Check(read.Status == ControlDraftStatus.ReadyForReview, "persisted ready");
            Check(store.ListDrafts()[0].Status == ControlDraftStatus.ReadyForReview, "listed ready");
            Check(store.ValidateDraft("fan").Ok && store.ReadDraft("fan").Status == ControlDraftStatus.ReadyForReview,
                "revalidate keeps ready");
        });

        Run("validate.records_failure_for_hash_matching_invalid_envelope", () =>
        {
            string root = Root("validate-failure");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft()));
            byte[] invalidEnvelope = Encoding.UTF8.GetBytes("{\"draftSchemaVersion\":1}");
            File.WriteAllBytes(DraftPath(root, "fan", "envelope.json"), invalidEnvelope);
            string meta = File.ReadAllText(DraftPath(root, "fan", "meta.json"));
            WriteMeta(root, "fan", meta.Replace(created.BaseSha256, Sha256Hex(invalidEnvelope), StringComparison.Ordinal));

            var validation = store.ValidateDraft("fan");
            Check(!validation.Ok, "validation failure recorded");
            Check(validation.Code == "missing_field" && validation.Path == "$.id", "failure code/path recorded");
            string updatedMeta = File.ReadAllText(DraftPath(root, "fan", "meta.json"));
            Check(updatedMeta.Contains(
                "\"validation\":{\"ok\":false,\"code\":\"missing_field\",\"path\":\"$.id\"}",
                StringComparison.Ordinal), "failed validation persisted");
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));
            ExpectStoreCode("draft_corrupt", () => store.RequestReview("fan", created.BaseSha256));
        });

        Run("request_review.rejects_recorded_validation_failure_then_recovers", () =>
        {
            string root = Root("review-validation-failed");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft()));
            store.ValidateDraft("fan");
            string meta = File.ReadAllText(DraftPath(root, "fan", "meta.json"));
            string failed = meta.Replace(
                "\"validation\":{\"ok\":true}",
                "\"validation\":{\"ok\":false,\"code\":\"invalid_text\",\"path\":\"$.title\"}",
                StringComparison.Ordinal);
            Check(failed != meta, "meta replacement applied");
            WriteMeta(root, "fan", failed);
            ExpectStoreCode("validation_failed", () => store.RequestReview("fan", created.BaseSha256));
            Check(store.ReadDraft("fan").Status == ControlDraftStatus.Draft, "still draft after validation_failed");
            Check(File.ReadAllText(DraftPath(root, "fan", "meta.json")) == failed, "failure request does not rewrite meta");
            Check(store.ValidateDraft("fan").Ok, "revalidate succeeds");
            var ready = store.RequestReview("fan", created.BaseSha256);
            Check(ready.Status == ControlDraftStatus.ReadyForReview, "recovers to ready");
        });

        Run("request_review.not_found_and_invalid_id", () =>
        {
            var store = new ControlGroupDraftStore(Root("review-errors"));
            ExpectStoreCode("draft_not_found", () => store.RequestReview("missing", new string('0', 64)));
            ExpectStoreCode("invalid_id", () => store.RequestReview("../escape", new string('0', 64)));
            ExpectStoreCode("invalid_id", () => store.ValidateDraft("Bad"));
        });
    }

    private static void RunInvalidEnvelopes()
    {
        Run("invalid.top_level_closed_and_dangerous_keys", () =>
        {
            string root = Root("invalid-top");
            var store = new ControlGroupDraftStore(root);
            string[] keys =
            {
                "stateRev", "ackOpId", "pending", "script", "path", "url",
                "xaml", "css", "style", "events", "layout", "templateDefinition", "device",
            };
            foreach (string key in keys)
            {
                var draft = ValidDraft();
                draft[key] = key == "stateRev" ? 0 : "x";
                ExpectValidation("unknown_field", "$." + key, () => store.CreateDraft(Json(draft)));
            }
            Check(store.ListDrafts().Count == 0, "no invalid drafts persisted");
        });

        Run("invalid.draft_schema_version", () =>
        {
            var store = new ControlGroupDraftStore(Root("invalid-version"));
            string raw = Json(ValidDraft());
            foreach (string replacement in new[] { "0", "2", "\"1\"", "1.0", "true", "null" })
            {
                string bad = raw.Replace("\"draftSchemaVersion\":1", "\"draftSchemaVersion\":" + replacement);
                ExpectValidation("invalid_version", "$.draftSchemaVersion", () => store.CreateDraft(bad));
            }
            ExpectValidation("missing_field", "$.draftSchemaVersion", () =>
            {
                var d = ValidDraft();
                d.Remove("draftSchemaVersion");
                store.CreateDraft(Json(d));
            });
        });

        Run("invalid.missing_top_fields", () =>
        {
            var store = new ControlGroupDraftStore(Root("invalid-missing-top"));
            foreach (string key in new[] { "id", "title", "template", "items" })
            {
                var draft = ValidDraft();
                draft.Remove(key);
                ExpectValidation("missing_field", "$." + key, () => store.CreateDraft(Json(draft)));
            }
        });

        Run("invalid.item_closed_forbidden_keys", () =>
        {
            var store = new ControlGroupDraftStore(Root("invalid-item"));
            string[] keys =
            {
                "stateRev", "ackOpId", "pending", "script", "path", "url",
                "xaml", "css", "style", "events", "command",
            };
            foreach (string key in keys)
            {
                var draft = ValidDraft();
                DraftItemNode(draft, 0)[key] = key == "stateRev" ? 0 : "x";
                ExpectValidation("unknown_field", "$.items[0]." + key, () => store.CreateDraft(Json(draft)));
            }
        });

        Run("invalid.props_dangerous_keys", () =>
        {
            var store = new ControlGroupDraftStore(Root("invalid-props"));
            string[] keys =
            {
                "style", "script", "xaml", "css", "url", "path", "command",
                "expression", "dll", "tpl", "layout", "device",
            };
            foreach (string key in keys)
            {
                var draft = ValidDraft();
                PropsNode(draft, 0)[key] = "x";
                ExpectValidation("unknown_field", "$.items[0].props." + key, () => store.CreateDraft(Json(draft)));
            }
        });

        Run("invalid.unknown_template_missing_slot_and_duplicates", () =>
        {
            var store = new ControlGroupDraftStore(Root("invalid-template"));
            ExpectValidation("unknown_template", "$.template",
                () => store.CreateDraft(Json(ValidDraft(template: "v4.unknown"))));
            ExpectValidation("missing_slot", "$.items.state",
                () => store.CreateDraft(Json(ValidDraft(template: "v4.slider_with_state"))));

            var dupId = ValidDraft(items: new JsonArray(SliderItem(), IconItem(id: "duty", slot: "lead")));
            ExpectValidation("duplicate_id", "$.items[1].id", () => store.CreateDraft(Json(dupId)));
            var dupSlot = ValidDraft(items: new JsonArray(SliderItem(id: "a"), SliderItem(id: "b")));
            ExpectValidation("duplicate_slot", "$.items[1].slot", () => store.CreateDraft(Json(dupSlot)));
            var badSlot = ValidDraft(items: new JsonArray(SliderItem(slot: "oops")));
            ExpectValidation("unknown_slot", "$.items[0].slot", () => store.CreateDraft(Json(badSlot)));
            var validIdButUnsafe = ValidDraft(id: "con");
            ExpectStoreCode("invalid_id", () => store.CreateDraft(Json(validIdButUnsafe)));
            var badId = ValidDraft(id: "Bad");
            ExpectValidation("invalid_id", "$.id", () => store.CreateDraft(Json(badId)));
            var badItemId = ValidDraft(items: new JsonArray(SliderItem(id: "Bad")));
            ExpectValidation("invalid_id", "$.items[0].id", () => store.CreateDraft(Json(badItemId)));
            var badSlotName = ValidDraft(items: new JsonArray(SliderItem(slot: "Bad")));
            ExpectValidation("invalid_slot", "$.items[0].slot", () => store.CreateDraft(Json(badSlotName)));
        });

        Run("invalid.title_and_text_rules", () =>
        {
            var store = new ControlGroupDraftStore(Root("invalid-text"));
            foreach (string title in new[] { "", "a\nb", "a\u202eb", "a\x00b" })
                ExpectValidation("invalid_text", "$.title", () => store.CreateDraft(Json(ValidDraft(title: title))));
            ExpectValidation("text_too_long", "$.title",
                () => store.CreateDraft(Json(ValidDraft(title: new string('x', 65)))));
            ExpectValidation("invalid_glyph", "$.items[0].props.glyph", () =>
            {
                var d = ValidDraft(items: new JsonArray(IconItem(mutateProps: p => p["glyph"] = "C:\\font.ttf")));
                store.CreateDraft(Json(d));
            });
        });

        Run("invalid.kind_cardinality_and_props_semantics", () =>
        {
            var store = new ControlGroupDraftStore(Root("invalid-semantics"));
            var wrongKind = ValidDraft(items: new JsonArray(SliderItem(kind: "v4.icon", props: new JsonObject { ["glyph"] = "\ue9ca" })));
            ExpectValidation("invalid_kind", "$.items[0].kind", () => store.CreateDraft(Json(wrongKind)));
            ExpectValidation("too_many_items", "$.items", () => store.CreateDraft(Json(ValidDraft(items: new JsonArray()))));
            var six = new JsonArray(SliderItem(), IconItem(id: "l1"), IconItem(id: "l2"), IconItem(id: "l3"),
                IconItem(id: "l4"), IconItem(id: "l5"));
            ExpectValidation("too_many_items", "$.items", () => store.CreateDraft(Json(ValidDraft(items: six))));

            var unquantized = ValidDraft(items: new JsonArray(SliderItem(mutateProps: p => p["value"] = 42)));
            ExpectValidation("not_quantized", "$.items[0].props.value", () => store.CreateDraft(Json(unquantized)));
            var bounds = ValidDraft(items: new JsonArray(SliderItem(mutateProps: p => { p["min"] = 100; p["max"] = 100; })));
            ExpectValidation("value_out_of_range", "$.items[0].props", () => store.CreateDraft(Json(bounds)));
            var boolMask = ValidDraft(items: new JsonArray(SliderItem(mutateProps: p => p["enabled"] = 1)));
            ExpectValidation("invalid_type", "$.items[0].props.enabled", () => store.CreateDraft(Json(boolMask)));
            var errorCode = ValidDraft(items: new JsonArray(SliderItem(mutateProps: p => p["errorCode"] = "BAD")));
            ExpectValidation("invalid_text", "$.items[0].props.errorCode", () => store.CreateDraft(Json(errorCode)));
            var missingMin = ValidDraft(items: new JsonArray(SliderItem(mutateProps: p => p.Remove("min"))));
            ExpectValidation("missing_field", "$.items[0].props.min", () => store.CreateDraft(Json(missingMin)));
        });

        Run("invalid.strict_json_duplicate_and_nonfinite", () =>
        {
            var store = new ControlGroupDraftStore(Root("invalid-json"));
            string raw = Json(ValidDraft());
            string duplicate = raw.Replace("\"draftSchemaVersion\":1", "\"draftSchemaVersion\":1,\"draftSchemaVersion\":1");
            ExpectValidation("duplicate_key", "$.draftSchemaVersion", () => store.CreateDraft(duplicate));
            string nan = raw.Replace("\"value\":40", "\"value\":NaN");
            ExpectValidation("non_finite_number", "$", () => store.CreateDraft(nan));
            string inf = raw.Replace("\"value\":40", "\"value\":Infinity");
            ExpectValidation("non_finite_number", "$", () => store.CreateDraft(inf));
            string overflow = raw.Replace("\"value\":40", "\"value\":1e400");
            ExpectValidation("invalid_number", "$.items[0].props.value", () => store.CreateDraft(overflow));
        });

        Run("invalid.utf8_surrogates_and_depth", () =>
        {
            var store = new ControlGroupDraftStore(Root("invalid-bytes"));
            ExpectValidation("invalid_json", "$", () => store.CreateDraft(new byte[] { 0xff }));
            string loneString = "{\"draftSchemaVersion\":1,\"id\":\"" + new string('\ud800', 1) + "\"}";
            ExpectValidation("invalid_json", "$", () => store.CreateDraft(loneString));
            string escapedLone = Json(ValidDraft(title: "x")).Replace("\"title\":\"x\"", "\"title\":\"\\ud800\"");
            ExpectValidation("invalid_text", "$.title", () => store.CreateDraft(escapedLone));

            string raw = Json(ValidDraft());
            string deep = new string('[', 13) + "0" + new string(']', 13);
            ExpectValidation("too_deep", "$", () => store.CreateDraft(raw.Replace("\"visible\":true", "\"visible\":" + deep)));
            string depth16 = new string('[', 12) + "0" + new string(']', 12);
            ExpectValidation("invalid_type", "$.items[0].props.visible",
                () => store.CreateDraft(raw.Replace("\"visible\":true", "\"visible\":" + depth16)));
        });
    }

    private static void RunLimits()
    {
        Run("limit.envelope_exactly_64k_and_plus_one", () =>
        {
            string raw = Json(ValidDraft());
            int pad = ControlGroupDraftStore.MaxEnvelopeBytes - Encoding.UTF8.GetByteCount(raw);
            var exactStore = new ControlGroupDraftStore(Root("limit-exact"));
            var exact = exactStore.CreateDraft(raw + new string(' ', pad));
            Check(exact.Envelope.Id == "fan", "exact 64KiB accepted");
            var overStore = new ControlGroupDraftStore(Root("limit-over"));
            ExpectValidation("draft_too_large", "$",
                () => overStore.CreateDraft(raw + new string(' ', pad + 1)));
            Check(overStore.ListDrafts().Count == 0, "oversize not persisted");
        });

        Run("limit.quota_64_drafts", () =>
        {
            string root = Root("limit-quota");
            var store = new ControlGroupDraftStore(root);
            for (int i = 0; i < ControlGroupDraftStore.MaxDraftsTotal; i++)
                store.CreateDraft(Json(ValidDraft(id: "d" + i.ToString("D3"))));
            Check(store.ListDrafts().Count == 64, "64 accepted");
            ExpectStoreCode("quota_exceeded", () =>
                store.CreateDraft(Json(ValidDraft(id: "overflow"))));
            Check(Directory.GetDirectories(Path.Combine(root, "drafts")).Length == 64, "no overflow dir");
        });

        Run("limits.temp_clean_after_operations", () =>
        {
            string root = Root("temp-clean");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft()));
            store.ValidateDraft("fan");
            var ready = store.RequestReview("fan", created.BaseSha256);
            var updated = store.UpdateDraft("fan", Json(ValidDraft(title: "Next")), ready.BaseSha256);
            Check(store.ValidateDraft("fan").Ok, "validate after update");
            store.RequestReview("fan", updated.BaseSha256);
            ExpectValidation("invalid_text", "$.title",
                () => store.CreateDraft(Json(ValidDraft(id: "bad", title: ""))));
            ExpectStoreCode("draft_id_collision", () =>
            {
                string collisionRoot = Root("temp-clean-case");
                var s = new ControlGroupDraftStore(collisionRoot);
                Directory.CreateDirectory(Path.Combine(collisionRoot, "drafts", "Fan"));
                s.CreateDraft(Json(ValidDraft()));
            });
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "tmp")).Length == 0, "tmp empty");
        });
    }

    private static void RunPathSafetyAndReparse()
    {
        Run("paths.traversal_and_bad_ids_rejected_everywhere", () =>
        {
            string root = Root("paths-traversal");
            var store = new ControlGroupDraftStore(root);
            string outside = Path.Combine(root, "..", "escaped-draft");
            string[] badIds =
            {
                "../escape", "a/b", "a\\b", "..", ".", "a:b", "fan/../x",
                "a" + new string('b', 48), "",
            };
            foreach (string id in badIds)
            {
                ExpectStoreCode("invalid_id", () => store.ReadDraft(id));
                ExpectStoreCode("invalid_id", () => store.ValidateDraft(id));
                ExpectStoreCode("invalid_id", () => store.UpdateDraft(id, Json(ValidDraft(id: "x")), new string('0', 64)));
                ExpectStoreCode("invalid_id", () => store.RequestReview(id, new string('0', 64)));
            }
            Check(!Directory.Exists(outside), "no traversal directory");
            Check(!File.Exists(Path.Combine(root, "..", "escaped-draft")), "no traversal file");
        });

        Run("paths.reserved_device_names_and_trailing_dot", () =>
        {
            string root = Root("paths-reserved");
            var store = new ControlGroupDraftStore(root);
            string[] bad =
            {
                "con", "prn", "aux", "nul", "com1", "com9", "lpt1", "lpt9",
                "con.txt", "nul.readme", "fan.", "fan..", "con..x",
            };
            foreach (string id in bad)
            {
                ExpectStoreCode("invalid_id", () => store.CreateDraft(Json(ValidDraft(id: id))));
                ExpectStoreCode("invalid_id", () => store.ReadDraft(id));
            }
            Check(store.ListDrafts().Count == 0, "no unsafe dirs created");
        });

        Run("paths.case_collision_rejected", () =>
        {
            string root = Root("paths-case");
            var store = new ControlGroupDraftStore(root);
            Directory.CreateDirectory(Path.Combine(root, "drafts", "Fan"));
            ExpectStoreCode("draft_id_collision", () => store.ReadDraft("fan"));
            ExpectStoreCode("draft_id_collision", () => store.ListDrafts());
            ExpectStoreCode("draft_id_collision", () => store.CreateDraft(Json(ValidDraft())));
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "drafts")).Length == 1 &&
                  Directory.GetFileSystemEntries(Path.Combine(root, "drafts"))[0]
                      .EndsWith(Path.DirectorySeparatorChar + "Fan", StringComparison.Ordinal),
                "lowercase duplicate not created");
        });

        Run("reparse.root_itself_rejected", () =>
        {
            string target = Path.Combine(_baseDir, "root-target");
            Directory.CreateDirectory(target);
            string link = Path.Combine(_baseDir, "root-link");
            CreateJunction(link, target);
            try
            {
                ExpectStoreCode("path_unsafe", () => new ControlGroupDraftStore(link));
                Check(Directory.GetFileSystemEntries(target).Length == 0, "target untouched");
            }
            finally
            {
                RemoveJunction(link);
            }
        });

        Run("reparse.new_root_under_junction_ancestor_rejected", () =>
        {
            string target = Path.Combine(_baseDir, "ancestor-target");
            Directory.CreateDirectory(target);
            string link = Path.Combine(_baseDir, "ancestor-link");
            CreateJunction(link, target);
            try
            {
                ExpectStoreCode("path_unsafe", () =>
                    new ControlGroupDraftStore(Path.Combine(link, "new-root")));
                Check(!Directory.Exists(Path.Combine(target, "new-root")), "child not created through link");
            }
            finally
            {
                RemoveJunction(link);
            }
        });

        Run("reparse.drafts_subdirectory_junction_rejected", () =>
        {
            string root = Root("reparse-drafts");
            var store = new ControlGroupDraftStore(root);
            string target = Path.Combine(_baseDir, "drafts-target");
            Directory.CreateDirectory(target);
            string drafts = Path.Combine(root, "drafts");
            Directory.Delete(drafts);
            string link = drafts;
            CreateJunction(link, target);
            try
            {
                ExpectStoreCode("path_unsafe", () => store.ListDrafts());
                ExpectStoreCode("path_unsafe", () => store.CreateDraft(Json(ValidDraft())));
                ExpectStoreCode("path_unsafe", () => store.ReadDraft("fan"));
                Check(Directory.GetFileSystemEntries(target).Length == 0, "junction target untouched");
            }
            finally
            {
                RemoveJunction(link);
            }
        });

        Run("reparse.draft_directory_junction_rejected", () =>
        {
            string sourceRoot = Root("reparse-draft-source");
            string targetRoot = Root("reparse-draft-target");
            var sourceStore = new ControlGroupDraftStore(sourceRoot);
            sourceStore.CreateDraft(Json(ValidDraft()));
            var targetStore = new ControlGroupDraftStore(targetRoot);
            string external = Path.Combine(_baseDir, "fan-external");
            Directory.Move(DraftDir(sourceRoot, "fan"), external);
            string link = DraftDir(targetRoot, "fan");
            CreateJunction(link, external);
            try
            {
                ExpectStoreCode("path_unsafe", () => targetStore.ReadDraft("fan"));
                ExpectStoreCode("path_unsafe", () => targetStore.ListDrafts());
                Check(File.Exists(Path.Combine(external, "envelope.json")), "external data untouched");
            }
            finally
            {
                RemoveJunction(link);
            }
        });
    }

    private static void RunLegacyIsolation()
    {
        Run("isolation.legacy_authoring_untouched_and_invisible", () =>
        {
            string legacy = Path.Combine(_baseDir, "WinControlBarDeck", "authoring");
            Directory.CreateDirectory(Path.Combine(legacy, "legacy-id"));
            string legacyFile = Path.Combine(legacy, "legacy-id", "custom-control.json");
            byte[] sentinel = Encoding.UTF8.GetBytes("{\"legacy\":true}");
            File.WriteAllBytes(legacyFile, sentinel);
            byte[] before = File.ReadAllBytes(legacyFile);
            DateTime beforeWrite = File.GetLastWriteTimeUtc(legacyFile);

            string root = Path.Combine(_baseDir, "WinControlBarDeck", "control-group-drafts-v4");
            var store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft(id: "legacy")));
            store.CreateDraft(Json(ValidDraft(id: "fan")));
            var list = store.ListDrafts();
            Check(list.Count == 2, "only new store drafts listed");
            Check(!list.Any(x => x.Envelope.Id == "legacy-id"), "legacy id not surfaced");
            ExpectStoreCode("draft_not_found", () => store.ReadDraft("legacy-id"));
            Check(File.ReadAllBytes(legacyFile).SequenceEqual(before), "legacy bytes untouched");
            Check(File.GetLastWriteTimeUtc(legacyFile) == beforeWrite, "legacy timestamp untouched");
            Check(Directory.GetFileSystemEntries(legacy).Length == 1, "legacy layout untouched");
            Check(!Directory.Exists(Path.Combine(root, "authoring")), "no nested authoring");
        });
    }

    private static void RunCorruption()
    {
        Run("corrupt.meta_syntax_unknown_field_duplicate_bad_hash", () =>
        {
            string root = Root("corrupt-meta-syntax");
            var store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft()));
            WriteMeta(root, "fan", "{bad");
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));
            ExpectStoreCode("draft_corrupt", () => store.ListDrafts());
            ExpectStoreCode("draft_corrupt", () => store.ValidateDraft("fan"));

            root = Root("corrupt-meta-unknown");
            store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft()));
            string meta = File.ReadAllText(DraftPath(root, "fan", "meta.json"));
            WriteMeta(root, "fan", meta.Replace("{", "{\"extra\":1,", StringComparison.Ordinal));
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));

            root = Root("corrupt-meta-duplicate");
            store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft()));
            meta = File.ReadAllText(DraftPath(root, "fan", "meta.json"));
            WriteMeta(root, "fan", meta.Replace("{", "{\"id\":\"fan\",", StringComparison.Ordinal));
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));

            root = Root("corrupt-meta-id");
            store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft()));
            meta = File.ReadAllText(DraftPath(root, "fan", "meta.json"));
            WriteMeta(root, "fan", meta.Replace("\"id\":\"fan\"", "\"id\":\"other\"", StringComparison.Ordinal));
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));

            root = Root("corrupt-meta-sha");
            store = new ControlGroupDraftStore(root);
            var rec = store.CreateDraft(Json(ValidDraft()));
            meta = File.ReadAllText(DraftPath(root, "fan", "meta.json"));
            WriteMeta(root, "fan", meta.Replace(rec.BaseSha256, new string('0', 64), StringComparison.Ordinal));
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));
        });

        Run("corrupt.meta_state_validation_invariant", () =>
        {
            string root = Root("corrupt-ready-no-validation");
            var store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft()));
            string meta = File.ReadAllText(DraftPath(root, "fan", "meta.json"));
            WriteMeta(root, "fan", meta.Replace("\"state\":\"draft\"", "\"state\":\"ready_for_review\"", StringComparison.Ordinal));
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));
            ExpectStoreCode("draft_corrupt", () => store.RequestReview("fan", Sha256Hex(File.ReadAllBytes(DraftPath(root, "fan", "envelope.json")))));
        });

        Run("corrupt.envelope_hash_truncate_invalid_utf8", () =>
        {
            string root = Root("corrupt-envelope-hash");
            var store = new ControlGroupDraftStore(root);
            var rec = store.CreateDraft(Json(ValidDraft()));
            string envelope = File.ReadAllText(DraftPath(root, "fan", "envelope.json"));
            WriteEnvelope(root, "fan", envelope.Replace("\"id\":\"fan\"", "\"id\":\"fah\"", StringComparison.Ordinal));
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));
            ExpectStoreCode("draft_corrupt", () => store.ListDrafts());
            ExpectStoreCode("draft_corrupt", () => store.ValidateDraft("fan", rec.BaseSha256));

            root = Root("corrupt-envelope-truncate");
            store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft()));
            File.WriteAllBytes(DraftPath(root, "fan", "envelope.json"), new byte[] { (byte)'{' });
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));

            root = Root("corrupt-envelope-utf8");
            store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft()));
            File.WriteAllBytes(DraftPath(root, "fan", "envelope.json"), new byte[] { 0xff, 0xfe });
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));
        });

        Run("corrupt.missing_files_and_extra_file", () =>
        {
            string root = Root("corrupt-missing-meta");
            var store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft()));
            File.Delete(DraftPath(root, "fan", "meta.json"));
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));

            root = Root("corrupt-missing-env");
            store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft()));
            File.Delete(DraftPath(root, "fan", "envelope.json"));
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));

            root = Root("corrupt-extra");
            store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft()));
            File.WriteAllText(Path.Combine(DraftDir(root, "fan"), "extra.txt"), "x");
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));
        });

        Run("corrupt.noncanonical_envelope_even_with_matching_hash", () =>
        {
            string root = Root("corrupt-noncanonical");
            var store = new ControlGroupDraftStore(root);
            var rec = store.CreateDraft(Json(ValidDraft()));
            string path = DraftPath(root, "fan", "envelope.json");
            byte[] modified = Encoding.UTF8.GetBytes(File.ReadAllText(path) + " ");
            File.WriteAllBytes(path, modified);
            string newHash = Sha256Hex(modified);
            string meta = File.ReadAllText(DraftPath(root, "fan", "meta.json"));
            WriteMeta(root, "fan", meta.Replace(rec.BaseSha256, newHash, StringComparison.Ordinal));
            ExpectStoreCode("draft_corrupt", () => store.ReadDraft("fan"));
            ExpectStoreCode("draft_corrupt", () => store.ValidateDraft("fan"));
        });

        Run("corrupt.list_fails_closed_and_does_not_skip", () =>
        {
            string root = Root("corrupt-list");
            var store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft(id: "alpha")));
            store.CreateDraft(Json(ValidDraft(id: "beta")));
            WriteMeta(root, "beta", "{broken");
            ExpectStoreCode("draft_corrupt", () => store.ListDrafts());
            Check(store.ReadDraft("alpha").Envelope.Id == "alpha", "good draft still readable directly");
        });

        Run("corrupt.operations_fail_and_do_not_overwrite", () =>
        {
            string root = Root("corrupt-immutable");
            var store = new ControlGroupDraftStore(root);
            var rec = store.CreateDraft(Json(ValidDraft()));
            WriteMeta(root, "fan", "{broken");
            byte[] metaBefore = File.ReadAllBytes(DraftPath(root, "fan", "meta.json"));
            byte[] envBefore = File.ReadAllBytes(DraftPath(root, "fan", "envelope.json"));
            ExpectStoreCode("draft_corrupt",
                () => store.UpdateDraft("fan", Json(ValidDraft(title: "x")), rec.BaseSha256));
            ExpectStoreCode("draft_corrupt", () => store.ValidateDraft("fan"));
            ExpectStoreCode("draft_corrupt", () => store.RequestReview("fan", rec.BaseSha256));
            Check(File.ReadAllBytes(DraftPath(root, "fan", "meta.json")).SequenceEqual(metaBefore), "meta not overwritten");
            Check(File.ReadAllBytes(DraftPath(root, "fan", "envelope.json")).SequenceEqual(envBefore), "env not overwritten");
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "tmp")).Length == 0, "no temp residue");
        });
    }

    private static void RunSecurityShape()
    {
        Run("security.reflection_no_execution_or_device_methods", () =>
        {
            string[] forbidden =
            {
                "approve", "install", "run", "start", "stop", "process",
                "device", "execute", "launch", "backend", "enable",
            };
            var types = new List<Type> { typeof(ControlGroupDraftStore) };
            types.AddRange(typeof(ControlGroupDraftStore).GetNestedTypes(
                BindingFlags.Public | BindingFlags.NonPublic));
            foreach (var method in types.SelectMany(type => type.GetMethods(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                         BindingFlags.Static | BindingFlags.DeclaredOnly)))
            {
                string lower = method.Name.ToLowerInvariant();
                foreach (string word in forbidden)
                    Check(!lower.Contains(word, StringComparison.Ordinal),
                        $"method {method.Name} contains forbidden {word}");
            }
            var publicNames = typeof(ControlGroupDraftStore).GetMethods(
                    BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(method => !method.IsSpecialName)
                .Select(method => method.Name)
                .Distinct()
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();
            string expected = "CreateDraft,ListDrafts,ReadDraft,RequestReview,UpdateDraft,ValidateDraft";
            Check(string.Join(",", publicNames) == expected, "only draft lifecycle public methods");
        });

        Run("security.store_creates_only_json_state_files", () =>
        {
            string root = Root("security-files");
            var store = new ControlGroupDraftStore(root);
            var rec = store.CreateDraft(Json(ValidDraft()));
            store.ValidateDraft("fan");
            var ready = store.RequestReview("fan", rec.BaseSha256);
            store.UpdateDraft("fan", Json(ValidDraft(title: "Next")), ready.BaseSha256);
            var relative = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            string expected = "drafts/fan/envelope.json,drafts/fan/meta.json";
            Check(string.Join(",", relative) == expected, "only envelope and meta sidecar files");
            Check(!relative.Any(path => path.EndsWith(".exe") || path.EndsWith(".dll") ||
                path.EndsWith(".py") || path.EndsWith(".ps1") || path.EndsWith(".cmd")),
                "no executable artifacts");
        });
    }

    // =====================================================================
    // Cross-instance / cross-process store lease, CAS and reader atomicity
    // =====================================================================

    private static void RunConcurrency()
    {
        Run("concurrency.same_process_multiple_stores_serialize_cas", () =>
        {
            string root = Root("conc-sameproc");
            var seed = new ControlGroupDraftStore(root);
            var created = seed.CreateDraft(Json(ValidDraft(id: "fan", title: "seed")), Utc(2026, 12, 27, 15, 0, 0));
            const int workers = 8;
            using var gate = new ManualResetEventSlim(false);
            var bag = new ConcurrentBag<(bool Ok, string Code, string Title, string Sha)>();
            var threads = new List<Thread>();
            for (int i = 0; i < workers; i++)
            {
                int index = i;
                var thread = new Thread(() =>
                {
                    gate.Wait();
                    try
                    {
                        // Each thread owns a separate store instance over the same
                        // root: the in-process Monitor does not protect these, only
                        // the store-owned file lease does.
                        var store = new ControlGroupDraftStore(root, TimeSpan.FromSeconds(10));
                        var record = store.UpdateDraft(
                            "fan",
                            Json(ValidDraft(id: "fan", title: "same-" + index.ToString(CultureInfo.InvariantCulture))),
                            created.BaseSha256,
                            Utc(2026, 12, 27, 15, 1, index));
                        bag.Add((true, "", record.Envelope.Title, record.BaseSha256));
                    }
                    catch (ControlDraftStoreException ex)
                    {
                        bag.Add((false, ex.Code, "", ""));
                    }
                    catch (Exception ex)
                    {
                        bag.Add((false, "unexpected:" + ex.GetType().Name, "", ""));
                    }
                });
                threads.Add(thread);
                thread.Start();
            }
            Thread.Sleep(50);
            gate.Set();
            foreach (var thread in threads)
                Check(thread.Join(30000), "store thread completed");

            var wins = bag.Where(r => r.Ok).ToList();
            var losses = bag.Where(r => !r.Ok).ToList();
            Check(wins.Count == 1, "exactly one same-process CAS update wins; got " + wins.Count);
            Check(losses.Count == workers - 1 && losses.All(r => r.Code is "base_sha_mismatch" or "store_busy"),
                "same-process losers get base_sha_mismatch or store_busy only; got " +
                string.Join(",", losses.Select(r => r.Code)));
            var final = new ControlGroupDraftStore(root).ReadDraft("fan");
            Check(final.BaseSha256 == wins[0].Sha && final.Envelope.Title == wins[0].Title,
                "stored draft matches the single winner");
            Check(Sha256Hex(File.ReadAllBytes(DraftPath(root, "fan", "envelope.json"))) == wins[0].Sha,
                "envelope bytes match winner sha");
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "tmp")).Length == 0,
                "tmp empty after same-process contention");
        });

        Run("concurrency.multiprocess_update_cas_single_winner", () =>
        {
            string root = Root("conc-mp-update");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft(id: "fan", title: "seed")));
            const int n = 6;
            long startAt = NowMs() + 1500;
            var procs = new List<Process>();
            for (int i = 0; i < n; i++)
            {
                procs.Add(StartWorker(
                    "update-race", root, "fan", created.BaseSha256,
                    "proc-" + i.ToString(CultureInfo.InvariantCulture),
                    startAt.ToString(CultureInfo.InvariantCulture)));
            }
            var parts = new List<string[]>();
            foreach (var proc in procs)
                parts.Add(ResultParts(FinishWorker(proc, 40000)));

            var wins = parts.Where(p => p.Length >= 4 && p[1] == "OK").ToList();
            var losses = parts.Where(p => p.Length >= 3 && p[1] == "ERR").ToList();
            Check(wins.Count == 1, "exactly one child process wins the CAS update; got " + wins.Count +
                " results: " + string.Join(" ; ", parts.Select(p => string.Join("|", p))));
            Check(losses.Count == n - 1, "all other child processes fail with a store error code");
            Check(losses.All(p => p[2] is "base_sha_mismatch" or "store_busy"),
                "child-process losers get base_sha_mismatch or store_busy; got " +
                string.Join(",", losses.Select(p => p[2])));
            string winnerSha = wins[0][2];
            string winnerTitle = wins[0][3];
            Check(IsSha256(winnerSha) && winnerTitle.StartsWith("proc-", StringComparison.Ordinal),
                "winner reported sha and title");
            var final = store.ReadDraft("fan");
            Check(final.BaseSha256 == winnerSha && final.Envelope.Title == winnerTitle,
                "final draft is exactly the single winner's version");
            Check(Sha256Hex(File.ReadAllBytes(DraftPath(root, "fan", "envelope.json"))) == winnerSha,
                "stored envelope bytes match winner sha");
            Check(File.ReadAllText(DraftPath(root, "fan", "meta.json")).Contains(winnerSha, StringComparison.Ordinal),
                "stored meta sidecar matches winner sha");
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "tmp")).Length == 0,
                "tmp empty after multi-process CAS race");
            Check(Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length == 2,
                "only envelope.json and meta.json remain after race");
        });

        Run("concurrency.multiprocess_create_race_single_winner", () =>
        {
            string root = Root("conc-mp-create");
            var store = new ControlGroupDraftStore(root);
            const int n = 6;
            long startAt = NowMs() + 1500;
            var procs = new List<Process>();
            for (int i = 0; i < n; i++)
            {
                procs.Add(StartWorker(
                    "create-race", root, "fan",
                    "creator-" + i.ToString(CultureInfo.InvariantCulture),
                    startAt.ToString(CultureInfo.InvariantCulture)));
            }
            var parts = new List<string[]>();
            foreach (var proc in procs)
                parts.Add(ResultParts(FinishWorker(proc, 40000)));
            var wins = parts.Where(p => p.Length >= 4 && p[1] == "OK").ToList();
            var losses = parts.Where(p => p.Length >= 3 && p[1] == "ERR").ToList();
            Check(wins.Count == 1, "exactly one child process creates the draft; got " + wins.Count +
                " results: " + string.Join(" ; ", parts.Select(p => string.Join("|", p))));
            Check(losses.Count == n - 1 && losses.All(p => p[2] is "draft_exists" or "store_busy"),
                "create race losers get draft_exists or store_busy; got " +
                string.Join(",", losses.Select(p => p[2])));
            string winnerSha = wins[0][2];
            string winnerTitle = wins[0][3];
            var final = store.ReadDraft("fan");
            Check(final.BaseSha256 == winnerSha && final.Envelope.Title == winnerTitle,
                "stored draft equals the single create winner");
            Check(Sha256Hex(File.ReadAllBytes(DraftPath(root, "fan", "envelope.json"))) == winnerSha,
                "created envelope bytes match reported sha");
            Check(Directory.GetDirectories(Path.Combine(root, "drafts")).Length == 1,
                "exactly one draft directory exists");
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "tmp")).Length == 0,
                "tmp empty after create race");
            Check(store.ValidateDraft("fan", winnerSha).Ok, "winning draft validates");
        });

        Run("concurrency.multiprocess_quota_enforced_under_lock", () =>
        {
            string root = Root("conc-mp-quota");
            var store = new ControlGroupDraftStore(root);
            for (int i = 0; i < ControlGroupDraftStore.MaxDraftsTotal - 1; i++)
                store.CreateDraft(Json(ValidDraft(id: "d" + i.ToString("D3", CultureInfo.InvariantCulture))));
            Check(store.ListDrafts().Count == ControlGroupDraftStore.MaxDraftsTotal - 1, "63 drafts seeded");
            long startAt = NowMs() + 1500;
            var a = StartWorker("create-race", root, "overflow-a", "quota a", startAt.ToString(CultureInfo.InvariantCulture));
            var b = StartWorker("create-race", root, "overflow-b", "quota b", startAt.ToString(CultureInfo.InvariantCulture));
            var parts = new[] { ResultParts(FinishWorker(a, 40000)), ResultParts(FinishWorker(b, 40000)) };
            int ok = parts.Count(p => p.Length >= 4 && p[1] == "OK");
            var losers = parts.Where(p => p.Length >= 3 && p[1] == "ERR").ToList();
            Check(ok == 1, "exactly one concurrent create fits the last quota slot; got " +
                string.Join(" ; ", parts.Select(p => string.Join("|", p))));
            Check(losers.Count == 1 && losers[0][2] is "quota_exceeded" or "store_busy",
                "the other create fails with quota_exceeded or store_busy; got " +
                string.Join(",", losers.Select(p => p[2])));
            Check(store.ListDrafts().Count == ControlGroupDraftStore.MaxDraftsTotal, "total drafts capped at 64");
            Check(Directory.GetDirectories(Path.Combine(root, "drafts")).Length == ControlGroupDraftStore.MaxDraftsTotal,
                "no 65th draft directory was created");
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "tmp")).Length == 0, "tmp empty after quota race");
        });

        Run("concurrency.multiprocess_readers_never_observe_partial_update", () =>
        {
            string root = Root("conc-mp-rw");
            var store = new ControlGroupDraftStore(root);
            var created = store.CreateDraft(Json(ValidDraft(id: "fan", title: "seed")));
            const int durationMs = 2400;
            long startAt = NowMs() + 1500;
            var workers = new List<Process>();
            for (int i = 0; i < 3; i++)
            {
                workers.Add(StartWorker(
                    "write-loop", root, "fan", i.ToString(CultureInfo.InvariantCulture),
                    durationMs.ToString(CultureInfo.InvariantCulture),
                    startAt.ToString(CultureInfo.InvariantCulture)));
            }
            for (int i = 0; i < 2; i++)
            {
                workers.Add(StartWorker(
                    "read-loop", root, "fan",
                    durationMs.ToString(CultureInfo.InvariantCulture),
                    startAt.ToString(CultureInfo.InvariantCulture)));
            }
            var writeParts = new List<string[]>();
            var readParts = new List<string[]>();
            foreach (var proc in workers)
            {
                var parts = ResultParts(FinishWorker(proc, 50000));
                if (parts.Length > 1 && parts[1] == "WRITES") writeParts.Add(parts);
                else if (parts.Length > 1 && parts[1] == "READS") readParts.Add(parts);
                else throw new Exception("unexpected worker result: " + string.Join("|", parts));
            }
            Check(writeParts.Count == 3 && readParts.Count == 2, "all writer and reader workers reported");
            int okWrites = writeParts.Sum(p => int.Parse(p[2], CultureInfo.InvariantCulture));
            int mismatches = writeParts.Sum(p => int.Parse(p[3], CultureInfo.InvariantCulture));
            int busyWrites = writeParts.Sum(p => int.Parse(p[4], CultureInfo.InvariantCulture));
            int writeErrors = writeParts.Sum(p => int.Parse(p[5], CultureInfo.InvariantCulture));
            int totalReads = readParts.Sum(p => int.Parse(p[2], CultureInfo.InvariantCulture));
            int readErrors = readParts.Sum(p => int.Parse(p[3], CultureInfo.InvariantCulture));
            Check(okWrites >= 10, "concurrent writers made progress; ok=" + okWrites);
            Check(writeErrors == 0 && busyWrites == 0,
                "writers saw no unexpected errors/busy; errors=" + writeErrors + " busy=" + busyWrites +
                " first=" + string.Join(",", writeParts.Select(p => p.Length > 6 ? p[6] : "")));
            Check(totalReads >= 10, "concurrent readers made progress; reads=" + totalReads);
            Check(readErrors == 0,
                "readers never observed draft_corrupt or torn state; errors=" + readErrors +
                " first=" + string.Join(",", readParts.Select(p => p.Length > 4 ? p[4] : "")));
            Check(mismatches >= 0, "cas mismatches counted");
            Console.WriteLine(
                $"INFO rw: okWrites={okWrites} mismatches={mismatches} busyWrites={busyWrites} writeErrors={writeErrors} reads={totalReads} readErrors={readErrors}");
            var final = store.ReadDraft("fan");
            Check(final.BaseSha256 != created.BaseSha256 && IsSha256(final.BaseSha256),
                "final state is a valid updated draft");
            Check(Sha256Hex(File.ReadAllBytes(DraftPath(root, "fan", "envelope.json"))) == final.BaseSha256,
                "final envelope hash matches meta baseSha256");
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "tmp")).Length == 0,
                "tmp empty after mixed reader/writer load");
            string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/'))
                .OrderBy(p => p, StringComparer.Ordinal).ToArray();
            Check(files.SequenceEqual(new[] { "drafts/fan/envelope.json", "drafts/fan/meta.json" }),
                "only the two JSON state files remain after mixed load; got " + string.Join(",", files));
        });

        Run("concurrency.reader_only_lock_token_churn_has_no_spurious_errors", () =>
        {
            string root = Root("conc-lock-churn");
            var store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft(id: "fan", title: "seed")));
            const int workers = 6;
            const int durationMs = 1800;
            long startAt = NowMs() + 1500;
            var procs = new List<Process>();
            for (int i = 0; i < workers; i++)
            {
                procs.Add(StartWorker(
                    "read-loop", root, "fan",
                    durationMs.ToString(CultureInfo.InvariantCulture),
                    startAt.ToString(CultureInfo.InvariantCulture)));
            }
            int totalReads = 0, errors = 0;
            var firstErrors = new List<string>();
            foreach (var proc in procs)
            {
                var parts = ResultParts(FinishWorker(proc, 40000));
                Check(parts.Length >= 5 && parts[1] == "READS", "churn worker reported READS");
                totalReads += int.Parse(parts[2], CultureInfo.InvariantCulture);
                errors += int.Parse(parts[3], CultureInfo.InvariantCulture);
                if (parts.Length > 4 && parts[4].Length > 0) firstErrors.Add(parts[4]);
            }
            Console.WriteLine($"INFO lock-churn: reads={totalReads} errors={errors} first={string.Join(",", firstErrors)}");
            Check(totalReads >= 50, "lock token churn readers made progress; reads=" + totalReads);
            Check(errors == 0,
                "delete-on-close token handoff produces no spurious store errors; errors=" + errors +
                " first=" + string.Join(",", firstErrors));
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "tmp")).Length == 0,
                "tmp empty after lock token churn");
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "drafts")).Length == 1,
                "only the seeded draft directory remains after churn");
        });

        Run("concurrency.busy_lock_fails_closed_then_recovers", () =>
        {
            string root = Root("conc-busy");
            var store = new ControlGroupDraftStore(root, TimeSpan.FromMilliseconds(250));
            var created = store.CreateDraft(Json(ValidDraft(id: "fan", title: "seed")));
            string ready = Path.Combine(_baseDir, "busy-ready-" + Guid.NewGuid().ToString("N"));
            string release = Path.Combine(_baseDir, "busy-release-" + Guid.NewGuid().ToString("N"));
            var holder = StartWorker("hold-lock", root, ready, release, "20000");
            try
            {
                WaitForFile(ready, 15000);
                var sw = Stopwatch.StartNew();
                ExpectStoreCode("store_busy", () => store.ReadDraft("fan"));
                ExpectStoreCode("store_busy", () => store.UpdateDraft("fan", Json(ValidDraft(id: "fan", title: "blocked")), created.BaseSha256));
                ExpectStoreCode("store_busy", () => store.CreateDraft(Json(ValidDraft(id: "other"))));
                ExpectStoreCode("store_busy", () => store.ListDrafts());
                Check(sw.ElapsedMilliseconds >= 4 * 200, "each busy call waits out its bounded timeout");
                Check(sw.ElapsedMilliseconds < 10000, "busy timeout stays bounded");
            }
            finally
            {
                File.WriteAllText(release, "go");
                var holderResult = FinishWorker(holder, 15000);
                Check(!holderResult.TimedOut && holderResult.ExitCode == 0, "lock holder exited cleanly");
            }
            // The foreign holder used a plain exclusive handle without DeleteOnClose,
            // so a zero-byte lock file remains: it must never be mistaken for a held lock.
            var after = store.ReadDraft("fan");
            Check(after.Envelope.Title == "seed" && after.BaseSha256 == created.BaseSha256,
                "draft unchanged while lock was held");
            ExpectStoreCode("draft_not_found", () => store.ReadDraft("other"));
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "tmp")).Length == 0,
                "stale lock file cleaned by the next operation");
        });

        Run("concurrency.killed_lock_holder_recovers_via_os_handle_close", () =>
        {
            string root = Root("conc-kill");
            var quick = new ControlGroupDraftStore(root, TimeSpan.FromMilliseconds(200));
            var created = quick.CreateDraft(Json(ValidDraft(id: "fan", title: "seed")));
            string ready = Path.Combine(_baseDir, "kill-ready-" + Guid.NewGuid().ToString("N"));
            string release = Path.Combine(_baseDir, "kill-release-" + Guid.NewGuid().ToString("N"));
            var holder = StartWorker("hold-lock", root, ready, release, "60000");
            WaitForFile(ready, 15000);
            ExpectStoreCode("store_busy", () => quick.UpdateDraft("fan", Json(ValidDraft(id: "fan", title: "blocked")), created.BaseSha256));
            try { holder.Kill(entireProcessTree: true); } catch { }
            var killed = FinishWorker(holder, 15000);
            Check(!killed.TimedOut, "lock holder process was terminated");
            // OS closed the dead process's handles, so the lease is free immediately,
            // even though the zero-byte token file was left behind.
            var after = new ControlGroupDraftStore(root, TimeSpan.FromMilliseconds(500)).ReadDraft("fan");
            Check(after.BaseSha256 == created.BaseSha256 && after.Envelope.Title == "seed",
                "draft intact and readable after lock holder was killed");
            var updated = new ControlGroupDraftStore(root).UpdateDraft(
                "fan", Json(ValidDraft(id: "fan", title: "after-kill")), created.BaseSha256);
            Check(updated.Envelope.Title == "after-kill", "draft mutable again after holder death");
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "tmp")).Length == 0,
                "stale lock token removed after recovery");
        });

        Run("concurrency.lock_path_unsafe_objects_rejected", () =>
        {
            string root = Root("conc-lock-path");
            var store = new ControlGroupDraftStore(root);
            store.CreateDraft(Json(ValidDraft(id: "fan")));
            string lockPath = Path.Combine(root, "tmp", "store.lock");

            // A directory substituted for the lease token must fail closed.
            Directory.CreateDirectory(lockPath);
            try
            {
                ExpectStoreCode("path_unsafe", () => store.ReadDraft("fan"));
                ExpectStoreCode("path_unsafe", () => store.UpdateDraft("fan", Json(ValidDraft(id: "fan", title: "x")), new string('0', 64)));
                ExpectStoreCode("path_unsafe", () => store.CreateDraft(Json(ValidDraft(id: "other"))));
                ExpectStoreCode("path_unsafe", () => store.ListDrafts());
            }
            finally
            {
                Directory.Delete(lockPath);
            }

            // A junction (reparse point) at the token path must also fail closed.
            string target = Path.Combine(_baseDir, "lock-target-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(target);
            CreateJunction(lockPath, target);
            try
            {
                ExpectStoreCode("path_unsafe", () => store.ReadDraft("fan"));
                ExpectStoreCode("path_unsafe", () => store.ListDrafts());
                Check(Directory.GetFileSystemEntries(target).Length == 0, "junction target untouched");
            }
            finally
            {
                RemoveJunction(lockPath);
            }

            // Removing the substituted object restores normal operation.
            var recovered = store.ReadDraft("fan");
            Check(recovered.Envelope.Id == "fan", "store recovers once unsafe lock path object is removed");
            Check(Directory.GetFileSystemEntries(Path.Combine(root, "tmp")).Length == 0, "tmp clean after lock path tests");
        });
    }

    // ---------- worker entrypoint (child process) ----------

    private static int RunWorker(string[] args)
    {
        try
        {
            string mode = args.Length > 1 ? args[1] : "";
            switch (mode)
            {
                case "update-race":
                {
                    string root = args[2], id = args[3], baseSha = args[4], title = args[5];
                    WaitUntil(long.Parse(args[6], CultureInfo.InvariantCulture));
                    var store = new ControlGroupDraftStore(root, TimeSpan.FromSeconds(20));
                    try
                    {
                        var record = store.UpdateDraft(id, Json(ValidDraft(id: id, title: title)), baseSha, DateTimeOffset.UtcNow);
                        Console.WriteLine("RESULT|OK|" + record.BaseSha256 + "|" + record.Envelope.Title);
                    }
                    catch (ControlDraftStoreException ex)
                    {
                        Console.WriteLine("RESULT|ERR|" + ex.Code);
                    }
                    return 0;
                }
                case "create-race":
                {
                    string root = args[2], id = args[3], title = args[4];
                    WaitUntil(long.Parse(args[5], CultureInfo.InvariantCulture));
                    var store = new ControlGroupDraftStore(root, TimeSpan.FromSeconds(20));
                    try
                    {
                        var record = store.CreateDraft(Json(ValidDraft(id: id, title: title)), DateTimeOffset.UtcNow);
                        Console.WriteLine("RESULT|OK|" + record.BaseSha256 + "|" + record.Envelope.Title);
                    }
                    catch (ControlDraftStoreException ex)
                    {
                        Console.WriteLine("RESULT|ERR|" + ex.Code);
                    }
                    return 0;
                }
                case "hold-lock":
                {
                    string root = args[2], readyFile = args[3], releaseFile = args[4];
                    int maxHoldMs = int.Parse(args[5], CultureInfo.InvariantCulture);
                    Directory.CreateDirectory(Path.Combine(root, "tmp"));
                    string lockPath = Path.Combine(root, "tmp", "store.lock");
                    using (var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                    {
                        File.WriteAllText(readyFile, "ready");
                        long end = Environment.TickCount64 + maxHoldMs;
                        while (!File.Exists(releaseFile) && Environment.TickCount64 < end)
                            Thread.Sleep(10);
                    }
                    Console.WriteLine("RESULT|RELEASED");
                    return 0;
                }
                case "read-loop":
                {
                    string root = args[2], id = args[3];
                    int durationMs = int.Parse(args[4], CultureInfo.InvariantCulture);
                    WaitUntil(long.Parse(args[5], CultureInfo.InvariantCulture));
                    var store = new ControlGroupDraftStore(root, TimeSpan.FromSeconds(20));
                    long end = Environment.TickCount64 + durationMs;
                    int reads = 0, errors = 0;
                    string firstError = "";
                    while (Environment.TickCount64 < end)
                    {
                        try
                        {
                            var record = store.ReadDraft(id);
                            if (record.Envelope.Id != id || !IsSha256(record.BaseSha256) ||
                                record.Envelope.Title.Length == 0 || record.Envelope.Items.Count == 0)
                            {
                                errors++;
                                if (firstError.Length == 0) firstError = "inconsistent_record";
                            }
                            reads++;
                            if ((reads & 7) == 0)
                            {
                                var list = store.ListDrafts();
                                if (list.Count != 1 || list[0].Envelope.Id != id)
                                {
                                    errors++;
                                    if (firstError.Length == 0) firstError = "inconsistent_list";
                                }
                            }
                        }
                        catch (ControlDraftStoreException ex)
                        {
                            errors++;
                            DiagWrite("read-loop " + ex.Code + " " + ex);
                            if (firstError.Length == 0) firstError = ex.Code;
                        }
                        catch (Exception ex)
                        {
                            errors++;
                            DiagWrite("read-loop unexpected " + ex);
                            if (firstError.Length == 0) firstError = ex.GetType().Name;
                        }
                    }
                    Console.WriteLine($"RESULT|READS|{reads}|{errors}|{firstError}");
                    return 0;
                }
                case "write-loop":
                {
                    string root = args[2], id = args[3], tag = args[4];
                    int durationMs = int.Parse(args[5], CultureInfo.InvariantCulture);
                    WaitUntil(long.Parse(args[6], CultureInfo.InvariantCulture));
                    var store = new ControlGroupDraftStore(root, TimeSpan.FromSeconds(20));
                    long end = Environment.TickCount64 + durationMs;
                    int ok = 0, mismatches = 0, busy = 0, errors = 0;
                    string firstError = "";
                    while (Environment.TickCount64 < end)
                    {
                        try
                        {
                            var current = store.ReadDraft(id);
                            string title = "w" + tag + "-" + ok.ToString(CultureInfo.InvariantCulture);
                            try
                            {
                                store.UpdateDraft(id, Json(ValidDraft(id: id, title: title)), current.BaseSha256, DateTimeOffset.UtcNow);
                                ok++;
                            }
                            catch (ControlDraftStoreException ex) when (ex.Code == "base_sha_mismatch")
                            {
                                mismatches++;
                            }
                            catch (ControlDraftStoreException ex) when (ex.Code == "store_busy")
                            {
                                busy++;
                            }
                        }
                        catch (ControlDraftStoreException ex)
                        {
                            errors++;
                            DiagWrite("write-loop " + ex.Code + " " + ex);
                            if (firstError.Length == 0) firstError = ex.Code;
                        }
                        catch (Exception ex)
                        {
                            errors++;
                            DiagWrite("write-loop unexpected " + ex);
                            if (firstError.Length == 0) firstError = ex.GetType().Name;
                        }
                    }
                    Console.WriteLine($"RESULT|WRITES|{ok}|{mismatches}|{busy}|{errors}|{firstError}");
                    return 0;
                }
                default:
                    Console.WriteLine("RESULT|ERR|unknown_worker_mode");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("RESULT|EXC|" + ex.GetType().Name + "|" + ex.Message.Replace('\r', ' ').Replace('\n', ' '));
            return 3;
        }
    }

    private sealed record WorkerResult(int ExitCode, string[] Lines, string Stderr, bool TimedOut);

    private static void DiagWrite(string text)
    {
        string? path = Environment.GetEnvironmentVariable("WCB_DRAFT_DIAG_LOG");
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            lock (typeof(Program))
                File.AppendAllText(path, DateTimeOffset.UtcNow.ToString("O") + " pid=" + Environment.ProcessId + " " + text + Environment.NewLine);
        }
        catch
        {
        }
    }

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static void WaitUntil(long startAtMs)
    {
        while (true)
        {
            long remaining = startAtMs - NowMs();
            if (remaining <= 0) break;
            Thread.Sleep((int)Math.Min(remaining, 25));
        }
    }

    private static Process StartWorker(params string[] workerArgs)
    {
        string exe = Environment.ProcessPath ?? throw new Exception("current process path unavailable");
        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            info.FileName = exe;
            info.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        }
        else
        {
            info.FileName = exe;
        }
        info.ArgumentList.Add("--worker");
        foreach (string arg in workerArgs)
            info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new Exception("failed to start worker process");
    }

    private static WorkerResult FinishWorker(Process process, int timeoutMs)
    {
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        bool exited = process.WaitForExit(timeoutMs);
        if (!exited)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            try { process.WaitForExit(5000); } catch { }
        }
        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        int exitCode = exited ? process.ExitCode : -1;
        process.Dispose();
        var lines = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        return new WorkerResult(exitCode, lines, stderr, !exited);
    }

    private static string[] ResultParts(WorkerResult result)
    {
        Check(!result.TimedOut, "worker process finished before timeout");
        Check(result.ExitCode == 0, "worker process exit code 0, got " + result.ExitCode + " stderr=" + result.Stderr);
        var lines = result.Lines.Where(l => l.StartsWith("RESULT|", StringComparison.Ordinal)).ToArray();
        Check(lines.Length == 1, "worker emitted exactly one RESULT line, got: " + string.Join(" / ", result.Lines));
        return lines[0].Split('|');
    }

    private static void WaitForFile(string path, int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (!File.Exists(path))
        {
            if (Environment.TickCount64 >= deadline)
                throw new Exception("timed out waiting for " + Path.GetFileName(path));
            Thread.Sleep(10);
        }
    }

    private static string Root(string name) => Path.Combine(_baseDir, name);

    private static string DraftDir(string root, string id) => Path.Combine(root, "drafts", id);

    private static string DraftPath(string root, string id, string file)
        => Path.Combine(root, "drafts", id, file);

    private static void WriteMeta(string root, string id, string content)
        => File.WriteAllText(DraftPath(root, id, "meta.json"), content, new UTF8Encoding(false));

    private static void WriteEnvelope(string root, string id, string content)
        => File.WriteAllText(DraftPath(root, id, "envelope.json"), content, new UTF8Encoding(false));

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute, int second)
        => new(year, month, day, hour, minute, second, TimeSpan.Zero);

    private static string Sha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static bool IsSha256(string value)
        => value.Length == 64 && value.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));

    private static JsonObject ValidDraft(
        string id = "fan",
        string template = "v4.slider_row",
        JsonArray? items = null,
        string title = "风扇控制",
        Action<JsonObject>? mutate = null)
    {
        var draft = new JsonObject
        {
            ["draftSchemaVersion"] = 1,
            ["id"] = id,
            ["title"] = title,
            ["template"] = template,
            ["items"] = items ?? new JsonArray(SliderItem()),
        };
        mutate?.Invoke(draft);
        return draft;
    }

    private static JsonObject SliderItem(
        string id = "duty",
        string slot = "main",
        string kind = "v4.slider",
        JsonObject? props = null,
        Action<JsonObject>? mutateProps = null)
    {
        var resolved = props ?? new JsonObject
        {
            ["visible"] = true,
            ["enabled"] = true,
            ["busy"] = false,
            ["min"] = 0,
            ["max"] = 100,
            ["step"] = 5,
            ["value"] = 40,
            ["unit"] = "%",
            ["showValue"] = true,
            ["automationName"] = "Fan duty",
        };
        mutateProps?.Invoke(resolved);
        return new JsonObject
        {
            ["id"] = id,
            ["slot"] = slot,
            ["kind"] = kind,
            ["props"] = resolved,
        };
    }

    private static JsonObject IconItem(
        string id = "lead",
        string slot = "lead",
        Action<JsonObject>? mutateProps = null)
    {
        var props = new JsonObject
        {
            ["glyph"] = "\ue9ca",
            ["size"] = "medium",
            ["tone"] = "default",
        };
        mutateProps?.Invoke(props);
        return new JsonObject
        {
            ["id"] = id,
            ["slot"] = slot,
            ["kind"] = "v4.icon",
            ["props"] = props,
        };
    }

    private static JsonObject TrailingItem(JsonObject props)
        => new()
        {
            ["id"] = "trail",
            ["slot"] = "trail",
            ["kind"] = "v4.slider_trailing_button",
            ["props"] = props,
        };

    private static JsonObject TextItem(
        string id,
        string slot,
        string text,
        string typography,
        int maxLines)
        => new()
        {
            ["id"] = id,
            ["slot"] = slot,
            ["kind"] = "v4.text",
            ["props"] = new JsonObject
            {
                ["text"] = text,
                ["typography"] = typography,
                ["maxLines"] = maxLines,
            },
        };

    private static JsonObject DraftItemNode(JsonObject draft, int index)
        => (JsonObject)((JsonArray)draft["items"]!)[index]!;

    private static JsonObject PropsNode(JsonObject draft, int index)
        => (JsonObject)DraftItemNode(draft, index)["props"]!;

    private static string Json(JsonNode node) => node.ToJsonString();

    private static void Run(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("FAIL " + name + ": " + ex);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void ExpectStoreCode(string expected, Action action)
    {
        try
        {
            action();
        }
        catch (ControlDraftStoreException ex)
        {
            if (ex.Code != expected)
                throw new Exception($"expected store code {expected}, got {ex.Code} ({ex.Message})");
            return;
        }
        throw new Exception($"expected store code {expected}, but action succeeded");
    }

    private static void ExpectValidation(string validationCode, string path, Action action)
    {
        try
        {
            action();
        }
        catch (ControlDraftStoreException ex)
        {
            if (ex.Code != "invalid_draft")
                throw new Exception($"expected invalid_draft, got {ex.Code} ({ex.Message})");
            if (ex.ValidationCode != validationCode || ex.ValidationPath != path)
            {
                throw new Exception(
                    $"expected validation {validationCode} at {path}, got {ex.ValidationCode} at {ex.ValidationPath}");
            }
            return;
        }
        throw new Exception($"expected validation {validationCode} at {path}, but action succeeded");
    }

    private static void CreateJunction(string link, string target)
    {
        var info = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            Arguments = "/d /c mklink /J \"" + link + "\" \"" + target + "\"",
        };
        using var process = Process.Start(info)!;
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0 || !Directory.Exists(link))
            throw new Exception("mklink /J failed: " + output);
        _junctionLinks.Add(link);
    }

    private static void RemoveJunction(string link)
    {
        _junctionLinks.Remove(link);
        try
        {
            if (Directory.Exists(link))
                Directory.Delete(link, recursive: false);
        }
        catch (Exception)
        {
        }
    }

    private static void CleanupWorkspace()
    {
        foreach (string link in _junctionLinks.ToArray())
            RemoveJunction(link);
        try
        {
            if (Directory.Exists(_baseDir))
                Directory.Delete(_baseDir, recursive: true);
        }
        catch (Exception)
        {
        }
    }
}
