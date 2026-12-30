using System.Globalization;

namespace Leaf.Registry;

/// <summary>One numbered schema version: the SQL that takes the database from the version before to this one.</summary>
internal sealed record Migration(int Version, string Sql);

/// <summary>S6.2 Y4 A (ADR-0005): the registry's schema versions. Each is applied once, in order, in its own
/// transaction (a failure rolls that whole version back). A database newer than <see cref="Latest"/> is never opened
/// or changed (SCHEMA_TOO_NEW). There are no down migrations.</summary>
internal static class Schema
{
    /// <summary>Version 1 (spec 4.1). Times are UTC ISO 8601 text; IDs are lower-case "D" Guid text (ADR-0001). A
    /// subproject's parent is in the same workspace: the composite foreign key makes that a database rule too.</summary>
    public static readonly Migration V1 = new(1, """
        CREATE TABLE workspaces (
          id TEXT PRIMARY KEY,
          owner_id TEXT NOT NULL,
          name TEXT NOT NULL,
          revision INTEGER NOT NULL DEFAULT 0,
          created_at TEXT NOT NULL
        );
        CREATE TABLE projects (
          id TEXT PRIMARY KEY,
          workspace_id TEXT NOT NULL REFERENCES workspaces(id),
          parent_project_id TEXT NULL,
          name TEXT NOT NULL,
          revision INTEGER NOT NULL DEFAULT 0,
          archived_at TEXT NULL,
          created_at TEXT NOT NULL,
          UNIQUE (workspace_id, id),
          FOREIGN KEY (workspace_id, parent_project_id) REFERENCES projects(workspace_id, id),
          CHECK (parent_project_id IS NULL OR parent_project_id <> id)
        );
        CREATE INDEX ix_projects_ws_parent ON projects(workspace_id, parent_project_id);
        CREATE TABLE project_members (
          project_id TEXT NOT NULL REFERENCES projects(id),
          actor_id TEXT NOT NULL,
          role TEXT NOT NULL CHECK (role IN ('owner', 'editor', 'viewer')),
          added_by TEXT NOT NULL,
          added_at TEXT NOT NULL,
          PRIMARY KEY (project_id, actor_id)
        );
        CREATE TABLE project_grants (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          actor_type TEXT NOT NULL CHECK (actor_type IN ('agent', 'service_worker', 'guest')),
          actor_id TEXT NOT NULL,
          actions TEXT NOT NULL CHECK (actions IN ('read', 'edit')),
          expires_at TEXT NOT NULL,
          issuer_id TEXT NOT NULL,
          created_at TEXT NOT NULL,
          revoked_at TEXT NULL
        );
        CREATE INDEX ix_grants_actor ON project_grants(actor_type, actor_id);
        CREATE TABLE cross_project_refs (
          id TEXT PRIMARY KEY,
          from_project_id TEXT NOT NULL REFERENCES projects(id),
          to_project_id TEXT NOT NULL REFERENCES projects(id),
          scope TEXT NOT NULL CHECK (scope = 'read'),
          expires_at TEXT NOT NULL,
          issuer_id TEXT NOT NULL,
          created_at TEXT NOT NULL,
          revoked_at TEXT NULL,
          CHECK (from_project_id <> to_project_id)
        );
        CREATE TABLE project_roots (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          path TEXT NOT NULL COLLATE NOCASE,
          access TEXT NOT NULL CHECK (access IN ('read', 'read_write')),
          registered_by TEXT NOT NULL,
          registered_at TEXT NOT NULL,
          UNIQUE (project_id, path)
        );
        """);

    /// <summary>Version 2 (S6.3 Z2 A, spec 4.1): sources, blobs, artifacts, provenance and the artifact events. The
    /// code that writes them is Leaf.Artifacts; the schema stays here, in one place. <c>finalize_to</c> is the state a
    /// Finalize asked for, written before the blob is published, so that a repair after a crash can finish it.</summary>
    public static readonly Migration V2 = new(2, """
        CREATE TABLE sources (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          root_id TEXT NOT NULL REFERENCES project_roots(id),
          relative_path TEXT NOT NULL COLLATE NOCASE,
          version INTEGER NOT NULL CHECK (version >= 1),
          sha256 TEXT NOT NULL CHECK (length(sha256) = 64),
          byte_length INTEGER NOT NULL CHECK (byte_length >= 0),
          modified_at TEXT NOT NULL,
          media_type TEXT NOT NULL,
          observed_at TEXT NOT NULL,
          registered_by TEXT NOT NULL,
          UNIQUE (root_id, relative_path, version)
        );
        CREATE TABLE blobs (
          sha256 TEXT PRIMARY KEY CHECK (length(sha256) = 64),
          byte_length INTEGER NOT NULL CHECK (byte_length >= 0),
          created_at TEXT NOT NULL
        );
        CREATE TABLE artifacts (
          id TEXT PRIMARY KEY,
          logical_id TEXT NOT NULL,
          version INTEGER NOT NULL CHECK (version >= 1),
          project_id TEXT NOT NULL REFERENCES projects(id),
          state TEXT NOT NULL CHECK (state IN ('staged', 'ready', 'review_required', 'approved', 'failed')),
          finalize_to TEXT NULL CHECK (finalize_to IS NULL OR finalize_to IN ('ready', 'review_required')),
          stale INTEGER NOT NULL DEFAULT 0 CHECK (stale IN (0, 1)),
          media_type TEXT NOT NULL,
          file_name TEXT NOT NULL,
          sha256 TEXT NOT NULL CHECK (length(sha256) = 64),
          byte_length INTEGER NOT NULL CHECK (byte_length >= 0),
          idempotency_key TEXT NULL,
          staging_name TEXT NULL,
          created_by TEXT NOT NULL,
          created_at TEXT NOT NULL,
          finalized_at TEXT NULL,
          error_code TEXT NULL,
          UNIQUE (logical_id, version),
          UNIQUE (project_id, idempotency_key)
        );
        CREATE INDEX ix_artifacts_sha ON artifacts(sha256);
        CREATE TABLE provenance (
          id TEXT PRIMARY KEY,
          artifact_id TEXT NOT NULL REFERENCES artifacts(id),
          relation TEXT NOT NULL CHECK (relation IN ('derived_from', 'extracted_from', 'translated_from', 'tested_by', 'cited_by')),
          source_id TEXT NULL REFERENCES sources(id),
          input_artifact_id TEXT NULL REFERENCES artifacts(id),
          locator_json TEXT NULL,
          created_at TEXT NOT NULL,
          CHECK ((source_id IS NULL) <> (input_artifact_id IS NULL)),
          CHECK (input_artifact_id IS NULL OR input_artifact_id <> artifact_id)
        );
        CREATE INDEX ix_provenance_source ON provenance(source_id);
        CREATE INDEX ix_provenance_input ON provenance(input_artifact_id);
        CREATE TABLE artifact_events (
          seq INTEGER PRIMARY KEY AUTOINCREMENT,
          artifact_id TEXT NOT NULL REFERENCES artifacts(id),
          actor_id TEXT NOT NULL,
          kind TEXT NOT NULL CHECK (kind IN ('staged', 'finalized', 'approved', 'stale', 'exported', 'reconciled', 'failed')),
          at TEXT NOT NULL,
          detail TEXT NOT NULL DEFAULT ''
        );
        CREATE TRIGGER artifact_events_append_only_u BEFORE UPDATE ON artifact_events BEGIN SELECT RAISE(ABORT, 'append only'); END;
        CREATE TRIGGER artifact_events_append_only_d BEFORE DELETE ON artifact_events BEGIN SELECT RAISE(ABORT, 'append only'); END;
        """);

    /// <summary>S6.4 Q2 A (ADR-0011): tasks, their steps, attempts, events, checkpoints, approvals and the outbox
    /// (V5.5 section 5.2). Events and approvals are append only; an outbox row only gets its delivered_at, once.</summary>
    public static readonly Migration V3 = new(3, """
        CREATE TABLE tasks (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          state TEXT NOT NULL CHECK (state IN ('created', 'ready', 'running', 'verifying', 'completed', 'waiting_permission',
            'waiting_resource', 'blocked', 'paused', 'needs_review', 'failed', 'cancel_requested', 'cancelled', 'superseded')),
          revision INTEGER NOT NULL DEFAULT 0 CHECK (revision >= 0),
          task_type TEXT NOT NULL,
          idempotency TEXT NOT NULL CHECK (idempotency IN ('safe', 'check_first', 'never_retry')),
          idempotency_key TEXT NULL,
          request_sha256 TEXT NOT NULL CHECK (length(request_sha256) = 64),
          priority INTEGER NOT NULL DEFAULT 0,
          resource_class TEXT NOT NULL CHECK (resource_class IN ('cpu', 'gpu', 'io')),
          exclusivity_key TEXT NULL,
          parameters_json TEXT NULL,
          requested_by TEXT NOT NULL,
          attempt_id TEXT NOT NULL,
          attempt_number INTEGER NOT NULL CHECK (attempt_number >= 1),
          max_attempts INTEGER NOT NULL CHECK (max_attempts BETWEEN 1 AND 10),
          lease_owner TEXT NULL,
          lease_token TEXT NULL,
          lease_until TEXT NULL,
          heartbeat_at TEXT NULL,
          needs_inspection INTEGER NOT NULL DEFAULT 0 CHECK (needs_inspection IN (0, 1)),
          current_step INTEGER NOT NULL DEFAULT 0,
          evidence_json TEXT NULL,
          error_code TEXT NULL,
          created_at TEXT NOT NULL,
          updated_at TEXT NOT NULL,
          UNIQUE (project_id, idempotency_key),
          CHECK ((lease_token IS NULL) = (lease_until IS NULL))
        );
        CREATE INDEX ix_tasks_ready ON tasks(state, priority, created_at);
        CREATE INDEX ix_tasks_project ON tasks(project_id, state);
        CREATE TABLE task_steps (
          id TEXT PRIMARY KEY,
          task_id TEXT NOT NULL REFERENCES tasks(id),
          sequence INTEGER NOT NULL CHECK (sequence >= 0),
          tool_id TEXT NOT NULL,
          state TEXT NOT NULL CHECK (state IN ('pending', 'done')),
          input_refs TEXT NOT NULL DEFAULT '[]',
          output_refs TEXT NOT NULL DEFAULT '[]',
          UNIQUE (task_id, sequence)
        );
        CREATE TABLE task_attempts (
          id TEXT PRIMARY KEY,
          task_id TEXT NOT NULL REFERENCES tasks(id),
          number INTEGER NOT NULL CHECK (number >= 1),
          worker_id TEXT NOT NULL,
          started_at TEXT NOT NULL,
          ended_at TEXT NULL,
          outcome TEXT NULL,
          error_code TEXT NULL,
          UNIQUE (task_id, number)
        );
        CREATE TABLE task_events (
          seq INTEGER PRIMARY KEY AUTOINCREMENT,
          task_id TEXT NOT NULL REFERENCES tasks(id),
          actor_id TEXT NOT NULL,
          old_state TEXT NULL,
          new_state TEXT NULL,
          kind TEXT NOT NULL CHECK (kind IN ('created', 'moved', 'claimed', 'step_done', 'checkpoint', 'needs_inspection',
            'inspected', 'reviewed', 'worker_lost')),
          detail TEXT NOT NULL DEFAULT '',
          at TEXT NOT NULL
        );
        CREATE INDEX ix_task_events_task ON task_events(task_id, seq);
        CREATE TRIGGER task_events_append_only_u BEFORE UPDATE ON task_events BEGIN SELECT RAISE(ABORT, 'append only'); END;
        CREATE TRIGGER task_events_append_only_d BEFORE DELETE ON task_events BEGIN SELECT RAISE(ABORT, 'append only'); END;
        CREATE TABLE task_checkpoints (
          id TEXT PRIMARY KEY,
          task_id TEXT NOT NULL REFERENCES tasks(id),
          attempt_id TEXT NOT NULL REFERENCES task_attempts(id),
          artifact_id TEXT NOT NULL REFERENCES artifacts(id),
          at TEXT NOT NULL
        );
        CREATE TABLE approvals (
          id TEXT PRIMARY KEY,
          task_id TEXT NOT NULL REFERENCES tasks(id),
          artifact_id TEXT NULL REFERENCES artifacts(id),
          reviewer TEXT NOT NULL,
          decision TEXT NOT NULL CHECK (decision IN ('approve', 'reject')),
          at TEXT NOT NULL
        );
        CREATE TRIGGER approvals_append_only_u BEFORE UPDATE ON approvals BEGIN SELECT RAISE(ABORT, 'append only'); END;
        CREATE TRIGGER approvals_append_only_d BEFORE DELETE ON approvals BEGIN SELECT RAISE(ABORT, 'append only'); END;
        CREATE TABLE outbox (
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          event_seq INTEGER NOT NULL UNIQUE REFERENCES task_events(seq),
          topic TEXT NOT NULL,
          payload TEXT NOT NULL,
          created_at TEXT NOT NULL,
          delivered_at TEXT NULL
        );
        CREATE TRIGGER outbox_delivered_only BEFORE UPDATE ON outbox
          WHEN OLD.delivered_at IS NOT NULL OR NEW.delivered_at IS NULL OR NEW.id IS NOT OLD.id OR NEW.event_seq IS NOT OLD.event_seq
            OR NEW.topic IS NOT OLD.topic OR NEW.payload IS NOT OLD.payload OR NEW.created_at IS NOT OLD.created_at
          BEGIN SELECT RAISE(ABORT, 'only delivered_at, once'); END;
        CREATE TRIGGER outbox_no_delete BEFORE DELETE ON outbox BEGIN SELECT RAISE(ABORT, 'append only'); END;
        """);

    /// <summary>S6.5 B3 A (ADR-0014): block notes. Every saved version is a whole, unchangeable document; nothing of a
    /// note is ever deleted except a rebuildable cache note (B7 A, NOTE-06), which the triggers check.</summary>
    public static readonly Migration V4 = new(4, """
        CREATE TABLE notes (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          title TEXT NOT NULL,
          lifecycle TEXT NOT NULL CHECK (lifecycle IN ('pinned', 'generated_draft', 'temp', 'cache', 'task_memory', 'evidence', 'project_knowledge')),
          revision INTEGER NOT NULL CHECK (revision >= 1),
          generated_by TEXT NULL,
          expires_at TEXT NULL,
          archived_at TEXT NULL,
          created_by TEXT NOT NULL,
          created_at TEXT NOT NULL,
          updated_at TEXT NOT NULL,
          CHECK ((lifecycle = 'temp') = (expires_at IS NOT NULL)),
          CHECK (lifecycle <> 'generated_draft' OR generated_by IS NOT NULL)
        );
        CREATE INDEX ix_notes_project ON notes(project_id, archived_at);
        CREATE TABLE note_revisions (
          id TEXT PRIMARY KEY,
          note_id TEXT NOT NULL REFERENCES notes(id),
          number INTEGER NOT NULL CHECK (number >= 1),
          document_json TEXT NOT NULL,
          document_sha256 TEXT NOT NULL CHECK (length(document_sha256) = 64),
          author_id TEXT NOT NULL,
          author_type TEXT NOT NULL,
          proposed_by TEXT NULL,
          reason TEXT NOT NULL DEFAULT '',
          created_at TEXT NOT NULL,
          UNIQUE (note_id, number)
        );
        CREATE TABLE note_proposals (
          id TEXT PRIMARY KEY,
          note_id TEXT NOT NULL REFERENCES notes(id),
          base_number INTEGER NOT NULL,
          document_json TEXT NOT NULL,
          document_sha256 TEXT NOT NULL CHECK (length(document_sha256) = 64),
          proposed_by TEXT NOT NULL,
          proposed_by_type TEXT NOT NULL,
          state TEXT NOT NULL CHECK (state IN ('open', 'accepted', 'rejected')),
          decided_by TEXT NULL,
          decided_at TEXT NULL,
          created_at TEXT NOT NULL
        );
        CREATE TABLE note_refs (
          note_id TEXT NOT NULL REFERENCES notes(id),
          revision_number INTEGER NOT NULL,
          kind TEXT NOT NULL CHECK (kind IN ('artifact', 'source', 'task')),
          ref_id TEXT NOT NULL,
          PRIMARY KEY (note_id, revision_number, kind, ref_id)
        );
        CREATE INDEX ix_note_refs_ref ON note_refs(kind, ref_id);
        CREATE TRIGGER note_revisions_no_update BEFORE UPDATE ON note_revisions BEGIN SELECT RAISE(ABORT, 'append only'); END;
        CREATE TRIGGER note_revisions_cache_only_delete BEFORE DELETE ON note_revisions
          WHEN (SELECT lifecycle FROM notes WHERE id = OLD.note_id) IS NOT 'cache' BEGIN SELECT RAISE(ABORT, 'only cache notes are deleted'); END;
        CREATE TRIGGER note_proposals_decided_once BEFORE UPDATE ON note_proposals
          WHEN OLD.state <> 'open' OR NEW.id IS NOT OLD.id OR NEW.note_id IS NOT OLD.note_id OR NEW.base_number IS NOT OLD.base_number
            OR NEW.document_json IS NOT OLD.document_json OR NEW.proposed_by IS NOT OLD.proposed_by
          BEGIN SELECT RAISE(ABORT, 'a proposal is decided once'); END;
        CREATE TRIGGER note_proposals_cache_only_delete BEFORE DELETE ON note_proposals
          WHEN (SELECT lifecycle FROM notes WHERE id = OLD.note_id) IS NOT 'cache' BEGIN SELECT RAISE(ABORT, 'only cache notes are deleted'); END;
        CREATE TRIGGER note_refs_cache_only_delete BEFORE DELETE ON note_refs
          WHEN (SELECT lifecycle FROM notes WHERE id = OLD.note_id) IS NOT 'cache' BEGIN SELECT RAISE(ABORT, 'only cache notes are deleted'); END;
        CREATE TRIGGER notes_cache_only_delete BEFORE DELETE ON notes
          WHEN OLD.lifecycle <> 'cache' BEGIN SELECT RAISE(ABORT, 'only cache notes are deleted'); END;
        """);

    /// <summary>S6.6 (G2, G4, G8 A; ADR-0017..0019): the knowledge-search index and the cache register.
    /// <list type="bullet">
    /// <item><c>search_docs</c>: one row per note block (and note title), artifact and source, with its text as it
    /// was and normalised (NFKC, lower case) for the exact check. Layer, review status, staleness and archiving are
    /// read live from the other tables at query time, never stored here.</item>
    /// <item><c>search_fts</c>: FTS4 (this Windows SQLite has no FTS5) over the tokens Leaf.Search cuts in C#
    /// (CJK in pairs of characters, other words whole); <c>docid</c> is <c>search_docs.id</c>.</item>
    /// <item><c>search_state</c>: what each item was indexed at (a note's revision).</item>
    /// <item><c>cache_entries</c>: cache key to a cache note or artifact, with what it depends on; only added and
    /// marked invalid once, never changed otherwise or deleted.</item>
    /// </list>
    /// The three search tables are a cache: Leaf.Search may empty and rebuild them.</summary>
    public static readonly Migration V5 = new(5, """
        CREATE TABLE search_docs (
          id INTEGER PRIMARY KEY,
          kind TEXT NOT NULL CHECK (kind IN ('note', 'artifact', 'source')),
          item_id TEXT NOT NULL,
          project_id TEXT NOT NULL REFERENCES projects(id),
          block_id TEXT NULL,
          text TEXT NOT NULL,
          norm TEXT NOT NULL
        );
        CREATE INDEX ix_search_docs_item ON search_docs(kind, item_id);
        CREATE INDEX ix_search_docs_project ON search_docs(project_id);
        CREATE VIRTUAL TABLE search_fts USING fts4(tokens, tokenize=simple);
        CREATE TABLE search_state (
          kind TEXT NOT NULL CHECK (kind IN ('note', 'artifact', 'source')),
          item_id TEXT NOT NULL,
          indexed_version INTEGER NOT NULL,
          PRIMARY KEY (kind, item_id)
        );
        CREATE TABLE cache_entries (
          key TEXT PRIMARY KEY CHECK (length(key) = 64),
          project_id TEXT NOT NULL REFERENCES projects(id),
          target_kind TEXT NOT NULL CHECK (target_kind IN ('note', 'artifact')),
          target_id TEXT NOT NULL,
          depends_json TEXT NOT NULL,
          created_by TEXT NOT NULL,
          created_at TEXT NOT NULL,
          invalidated_at TEXT NULL,
          reason TEXT NULL,
          CHECK ((invalidated_at IS NULL) = (reason IS NULL))
        );
        CREATE INDEX ix_cache_target ON cache_entries(target_kind, target_id);
        CREATE TRIGGER cache_entries_invalidate_once BEFORE UPDATE ON cache_entries
          WHEN OLD.invalidated_at IS NOT NULL OR NEW.key IS NOT OLD.key OR NEW.project_id IS NOT OLD.project_id
            OR NEW.target_kind IS NOT OLD.target_kind OR NEW.target_id IS NOT OLD.target_id OR NEW.depends_json IS NOT OLD.depends_json
            OR NEW.created_by IS NOT OLD.created_by OR NEW.created_at IS NOT OLD.created_at
          BEGIN SELECT RAISE(ABORT, 'a cache entry is only marked invalid, once'); END;
        CREATE TRIGGER cache_entries_no_delete BEFORE DELETE ON cache_entries BEGIN SELECT RAISE(ABORT, 'cache entries are kept'); END;
        """);

    /// <summary>S6.7 (spec _handoff/S6_7_TOOL_BUS_SPEC_zh_TW.md, P4, P8 A, D2): the tool bus. Every call it decides,
    /// allowed or denied, is a tool_calls row: append only, its end written once, and a failure's hypothesis and
    /// verified root cause each filled once afterwards (by a person). An approval is one person's yes to one call and
    /// is used once. tool_task_owners records who submitted a task through the bus and each step's parameters.</summary>
    public static readonly Migration V6 = new(6, """
        CREATE TABLE tool_task_owners (
          task_id TEXT PRIMARY KEY REFERENCES tasks(id),
          actor_id TEXT NOT NULL,
          actor_type TEXT NOT NULL CHECK (actor_type IN ('user', 'agent', 'service_worker', 'guest')),
          steps_json TEXT NOT NULL,
          created_at TEXT NOT NULL
        );
        CREATE TRIGGER tool_task_owners_no_update BEFORE UPDATE ON tool_task_owners BEGIN SELECT RAISE(ABORT, 'a task owner is never changed'); END;
        CREATE TRIGGER tool_task_owners_no_delete BEFORE DELETE ON tool_task_owners BEGIN SELECT RAISE(ABORT, 'a task owner is kept'); END;
        CREATE TABLE tool_approvals (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          tool_id TEXT NOT NULL,
          tool_version TEXT NOT NULL,
          call_sha TEXT NOT NULL CHECK (length(call_sha) = 64),
          approved_by TEXT NOT NULL,
          created_at TEXT NOT NULL,
          expires_at TEXT NOT NULL,
          used_at TEXT NULL,
          used_by_call TEXT NULL,
          CHECK ((used_at IS NULL) = (used_by_call IS NULL))
        );
        CREATE INDEX ix_tool_approvals_call ON tool_approvals(call_sha);
        CREATE TRIGGER tool_approvals_use_once BEFORE UPDATE ON tool_approvals
          WHEN OLD.used_at IS NOT NULL OR NEW.id IS NOT OLD.id OR NEW.project_id IS NOT OLD.project_id OR NEW.tool_id IS NOT OLD.tool_id
            OR NEW.tool_version IS NOT OLD.tool_version OR NEW.call_sha IS NOT OLD.call_sha OR NEW.approved_by IS NOT OLD.approved_by
            OR NEW.created_at IS NOT OLD.created_at OR NEW.expires_at IS NOT OLD.expires_at
          BEGIN SELECT RAISE(ABORT, 'an approval is only used, once'); END;
        CREATE TRIGGER tool_approvals_no_delete BEFORE DELETE ON tool_approvals BEGIN SELECT RAISE(ABORT, 'approvals are kept'); END;
        CREATE TABLE tool_calls (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL,
          task_id TEXT NULL,
          step_seq INTEGER NULL,
          tool_id TEXT NOT NULL,
          tool_version TEXT NOT NULL,
          actor_id TEXT NOT NULL,
          actor_type TEXT NOT NULL,
          worker_id TEXT NULL,
          operations TEXT NOT NULL,
          decision TEXT NOT NULL CHECK (decision IN ('allowed', 'denied')),
          deny_code TEXT NULL,
          deny_detail TEXT NULL,
          grants_json TEXT NOT NULL,
          approval_id TEXT NULL,
          inputs_json TEXT NOT NULL,
          params_sha TEXT NULL,
          cache_key TEXT NULL,
          started_at TEXT NOT NULL,
          finished_at TEXT NULL,
          outcome TEXT NULL CHECK (outcome IN ('checked', 'denied', 'succeeded', 'cached', 'failed', 'cancelled', 'timed_out')),
          outputs_json TEXT NULL,
          error_code TEXT NULL,
          error_category TEXT NULL,
          exit_code INTEGER NULL,
          log_ref TEXT NULL,
          repro_steps TEXT NULL,
          retryability TEXT NULL,
          hypothesis TEXT NULL,
          verified_root_cause TEXT NULL,
          CHECK ((decision = 'denied') = (deny_code IS NOT NULL)),
          CHECK ((finished_at IS NULL) = (outcome IS NULL))
        );
        CREATE INDEX ix_tool_calls_project ON tool_calls(project_id, started_at);
        CREATE INDEX ix_tool_calls_task ON tool_calls(task_id, step_seq);
        CREATE TRIGGER tool_calls_append_only BEFORE UPDATE ON tool_calls
          WHEN NEW.id IS NOT OLD.id OR NEW.project_id IS NOT OLD.project_id OR NEW.task_id IS NOT OLD.task_id
            OR NEW.step_seq IS NOT OLD.step_seq OR NEW.tool_id IS NOT OLD.tool_id OR NEW.tool_version IS NOT OLD.tool_version
            OR NEW.actor_id IS NOT OLD.actor_id OR NEW.actor_type IS NOT OLD.actor_type OR NEW.worker_id IS NOT OLD.worker_id
            OR NEW.operations IS NOT OLD.operations OR NEW.decision IS NOT OLD.decision OR NEW.deny_code IS NOT OLD.deny_code
            OR NEW.deny_detail IS NOT OLD.deny_detail OR NEW.grants_json IS NOT OLD.grants_json OR NEW.approval_id IS NOT OLD.approval_id
            OR NEW.inputs_json IS NOT OLD.inputs_json OR NEW.params_sha IS NOT OLD.params_sha OR NEW.started_at IS NOT OLD.started_at
            OR (OLD.cache_key IS NOT NULL AND NEW.cache_key IS NOT OLD.cache_key)
            OR (OLD.finished_at IS NOT NULL AND (NEW.finished_at IS NOT OLD.finished_at OR NEW.outcome IS NOT OLD.outcome
              OR NEW.outputs_json IS NOT OLD.outputs_json OR NEW.error_code IS NOT OLD.error_code OR NEW.error_category IS NOT OLD.error_category
              OR NEW.exit_code IS NOT OLD.exit_code OR NEW.log_ref IS NOT OLD.log_ref OR NEW.repro_steps IS NOT OLD.repro_steps
              OR NEW.retryability IS NOT OLD.retryability OR NEW.cache_key IS NOT OLD.cache_key))
            OR (OLD.hypothesis IS NOT NULL AND NEW.hypothesis IS NOT OLD.hypothesis)
            OR (OLD.verified_root_cause IS NOT NULL AND NEW.verified_root_cause IS NOT OLD.verified_root_cause)
          BEGIN SELECT RAISE(ABORT, 'a tool call record is append only'); END;
        CREATE TRIGGER tool_calls_no_delete BEFORE DELETE ON tool_calls BEGIN SELECT RAISE(ABORT, 'tool call records are kept'); END;
        """);

    /// <summary>S6.8 (spec _handoff/S6_8_HANDOFF_AGENT_SPEC_zh_TW.md, H3-H7 A): roles, workflow runs, the task of each
    /// plan node and handoffs. A role is only disabled, once; a run is only cancelled, once; a node's task gets its QA
    /// report once and is replaced once; a handoff leaves "open" once. Nothing here is ever deleted.</summary>
    public static readonly Migration V7 = new(7, """
        CREATE TABLE agent_profiles (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          name TEXT NOT NULL,
          summary TEXT NOT NULL,
          tools_json TEXT NOT NULL,
          created_by TEXT NOT NULL,
          created_at TEXT NOT NULL,
          disabled_at TEXT NULL,
          disabled_by TEXT NULL,
          UNIQUE (project_id, name),
          CHECK ((disabled_at IS NULL) = (disabled_by IS NULL))
        );
        CREATE TRIGGER agent_profiles_disable_once BEFORE UPDATE ON agent_profiles
          WHEN OLD.disabled_at IS NOT NULL OR NEW.id IS NOT OLD.id OR NEW.project_id IS NOT OLD.project_id OR NEW.name IS NOT OLD.name
            OR NEW.summary IS NOT OLD.summary OR NEW.tools_json IS NOT OLD.tools_json OR NEW.created_by IS NOT OLD.created_by
            OR NEW.created_at IS NOT OLD.created_at
          BEGIN SELECT RAISE(ABORT, 'a role is only disabled, once'); END;
        CREATE TRIGGER agent_profiles_no_delete BEFORE DELETE ON agent_profiles BEGIN SELECT RAISE(ABORT, 'roles are kept'); END;
        CREATE TABLE workflow_runs (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          plan_sha TEXT NOT NULL CHECK (length(plan_sha) = 64),
          plan_json TEXT NOT NULL,
          started_by TEXT NOT NULL,
          started_by_type TEXT NOT NULL CHECK (started_by_type IN ('user', 'agent', 'service_worker')),
          profile_id TEXT NULL REFERENCES agent_profiles(id),
          created_at TEXT NOT NULL,
          cancelled_at TEXT NULL,
          cancelled_by TEXT NULL,
          CHECK ((cancelled_at IS NULL) = (cancelled_by IS NULL))
        );
        CREATE INDEX ix_workflow_runs_project ON workflow_runs(project_id, created_at);
        CREATE TRIGGER workflow_runs_cancel_once BEFORE UPDATE ON workflow_runs
          WHEN OLD.cancelled_at IS NOT NULL OR NEW.id IS NOT OLD.id OR NEW.project_id IS NOT OLD.project_id OR NEW.plan_sha IS NOT OLD.plan_sha
            OR NEW.plan_json IS NOT OLD.plan_json OR NEW.started_by IS NOT OLD.started_by OR NEW.started_by_type IS NOT OLD.started_by_type
            OR NEW.profile_id IS NOT OLD.profile_id OR NEW.created_at IS NOT OLD.created_at
          BEGIN SELECT RAISE(ABORT, 'a workflow run is only cancelled, once'); END;
        CREATE TRIGGER workflow_runs_no_delete BEFORE DELETE ON workflow_runs BEGIN SELECT RAISE(ABORT, 'workflow runs are kept'); END;
        CREATE TABLE workflow_node_tasks (
          task_id TEXT PRIMARY KEY REFERENCES tasks(id),
          run_id TEXT NOT NULL REFERENCES workflow_runs(id),
          node_id TEXT NOT NULL,
          submitted_by TEXT NOT NULL,
          submitted_type TEXT NOT NULL CHECK (submitted_type IN ('user', 'agent', 'service_worker')),
          profile_id TEXT NULL REFERENCES agent_profiles(id),
          handoff_id TEXT NULL,
          inputs_json TEXT NOT NULL,
          created_at TEXT NOT NULL,
          qa_artifact TEXT NULL REFERENCES artifacts(id),
          qa_passed INTEGER NULL CHECK (qa_passed IN (0, 1)),
          replaced_at TEXT NULL,
          CHECK ((qa_artifact IS NULL) = (qa_passed IS NULL))
        );
        CREATE UNIQUE INDEX ux_workflow_node_current ON workflow_node_tasks(run_id, node_id) WHERE replaced_at IS NULL;
        CREATE TRIGGER workflow_node_tasks_once BEFORE UPDATE ON workflow_node_tasks
          WHEN NEW.task_id IS NOT OLD.task_id OR NEW.run_id IS NOT OLD.run_id OR NEW.node_id IS NOT OLD.node_id
            OR NEW.submitted_by IS NOT OLD.submitted_by OR NEW.submitted_type IS NOT OLD.submitted_type OR NEW.profile_id IS NOT OLD.profile_id
            OR NEW.handoff_id IS NOT OLD.handoff_id OR NEW.inputs_json IS NOT OLD.inputs_json OR NEW.created_at IS NOT OLD.created_at
            OR (OLD.qa_artifact IS NOT NULL AND (NEW.qa_artifact IS NOT OLD.qa_artifact OR NEW.qa_passed IS NOT OLD.qa_passed))
            OR (OLD.replaced_at IS NOT NULL AND NEW.replaced_at IS NOT OLD.replaced_at)
          BEGIN SELECT RAISE(ABORT, 'a node task only gets its QA report once and is replaced once'); END;
        CREATE TRIGGER workflow_node_tasks_no_delete BEFORE DELETE ON workflow_node_tasks BEGIN SELECT RAISE(ABORT, 'node tasks are kept'); END;
        CREATE TABLE handoffs (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          run_id TEXT NOT NULL REFERENCES workflow_runs(id),
          source_task_id TEXT NOT NULL REFERENCES tasks(id),
          from_actor TEXT NOT NULL,
          from_type TEXT NOT NULL CHECK (from_type IN ('user', 'agent', 'service_worker')),
          to_actor TEXT NULL,
          snapshot_json TEXT NOT NULL,
          snapshot_sha TEXT NOT NULL CHECK (length(snapshot_sha) = 64),
          state TEXT NOT NULL CHECK (state IN ('open', 'accepted', 'blocked', 'cancelled', 'superseded')),
          reason TEXT NULL,
          created_at TEXT NOT NULL,
          ended_at TEXT NULL,
          ended_by TEXT NULL,
          ended_type TEXT NULL CHECK (ended_type IN ('user', 'agent', 'service_worker')),
          ended_profile TEXT NULL REFERENCES agent_profiles(id),
          CHECK ((state = 'open') = (ended_at IS NULL)),
          CHECK ((ended_at IS NULL) = (ended_by IS NULL))
        );
        CREATE INDEX ix_handoffs_run ON handoffs(run_id, created_at);
        CREATE TRIGGER handoffs_end_once BEFORE UPDATE ON handoffs
          WHEN OLD.state IS NOT 'open' OR NEW.id IS NOT OLD.id OR NEW.project_id IS NOT OLD.project_id OR NEW.run_id IS NOT OLD.run_id
            OR NEW.source_task_id IS NOT OLD.source_task_id OR NEW.from_actor IS NOT OLD.from_actor OR NEW.from_type IS NOT OLD.from_type
            OR NEW.to_actor IS NOT OLD.to_actor OR NEW.snapshot_json IS NOT OLD.snapshot_json OR NEW.snapshot_sha IS NOT OLD.snapshot_sha
            OR NEW.created_at IS NOT OLD.created_at
          BEGIN SELECT RAISE(ABORT, 'a handoff only leaves open, once'); END;
        CREATE TRIGGER handoffs_no_delete BEFORE DELETE ON handoffs BEGIN SELECT RAISE(ABORT, 'handoffs are kept'); END;
        """);

    /// <summary>S6.10 (spec _handoff/S6_10_WORKSPACE_FILES_SPEC_zh_TW.md, X9 A, ADR-0029): what was done to the files
    /// of project folders, and folder access changes. One row per item; never changed, never deleted. <c>result</c> is
    /// "ok", "skipped" or an error code; paths are relative to their project folder.</summary>
    public static readonly Migration V8 = new(8, """
        CREATE TABLE file_operations (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          actor_id TEXT NOT NULL,
          actor_type TEXT NOT NULL CHECK (actor_type IN ('user', 'agent', 'service_worker', 'guest')),
          action TEXT NOT NULL CHECK (action IN ('mkdir', 'rename', 'copy', 'move', 'root_access')),
          root_id TEXT NOT NULL REFERENCES project_roots(id),
          path TEXT NOT NULL,
          target_root_id TEXT NULL REFERENCES project_roots(id),
          target_path TEXT NULL,
          sha256 TEXT NULL CHECK (sha256 IS NULL OR length(sha256) = 64),
          detail TEXT NULL,
          result TEXT NOT NULL,
          created_at TEXT NOT NULL
        );
        CREATE INDEX ix_file_operations_project ON file_operations(project_id, created_at);
        CREATE TRIGGER file_operations_append_only BEFORE UPDATE ON file_operations
          BEGIN SELECT RAISE(ABORT, 'file operation records are append only'); END;
        CREATE TRIGGER file_operations_no_delete BEFORE DELETE ON file_operations BEGIN SELECT RAISE(ABORT, 'file operation records are kept'); END;
        """);

    /// <summary>S6.15 (K2 A): index note links with artifact, source and task references.</summary>
    public static readonly Migration V9 = new(9, """
        CREATE TABLE note_refs_v9 (
          note_id TEXT NOT NULL REFERENCES notes(id),
          revision_number INTEGER NOT NULL,
          kind TEXT NOT NULL CHECK (kind IN ('artifact', 'source', 'task', 'note')),
          ref_id TEXT NOT NULL,
          PRIMARY KEY (note_id, revision_number, kind, ref_id)
        );
        INSERT INTO note_refs_v9 SELECT note_id, revision_number, kind, ref_id FROM note_refs;
        DROP TABLE note_refs;
        ALTER TABLE note_refs_v9 RENAME TO note_refs;
        CREATE INDEX ix_note_refs_ref ON note_refs(kind, ref_id);
        CREATE TRIGGER note_refs_cache_only_delete BEFORE DELETE ON note_refs
          WHEN (SELECT lifecycle FROM notes WHERE id = OLD.note_id) IS NOT 'cache' BEGIN SELECT RAISE(ABORT, 'only cache notes are deleted'); END;
        """);

    /// <summary>S6.24 (N1 A, ADR-0041): a cancelled source registration. The rows of <c>sources</c> stay, because
    /// artifacts, notes and tasks refer to them. One row covers every version of the file at that place;
    /// <c>restored_at</c> is set when the file is registered again. Never deleted.</summary>
    public static readonly Migration V10 = new(10, """
        CREATE TABLE source_cancellations (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          root_id TEXT NOT NULL REFERENCES project_roots(id),
          relative_path TEXT NOT NULL COLLATE NOCASE,
          cancelled_by TEXT NOT NULL,
          cancelled_at TEXT NOT NULL,
          restored_by TEXT NULL,
          restored_at TEXT NULL,
          CHECK ((restored_by IS NULL) = (restored_at IS NULL))
        );
        CREATE UNIQUE INDEX ix_source_cancellations_now ON source_cancellations(root_id, relative_path) WHERE restored_at IS NULL;
        CREATE TRIGGER source_cancellations_restore_once BEFORE UPDATE ON source_cancellations
          WHEN OLD.restored_at IS NOT NULL OR NEW.restored_at IS NULL OR NEW.id IS NOT OLD.id OR NEW.project_id IS NOT OLD.project_id
            OR NEW.root_id IS NOT OLD.root_id OR NEW.relative_path IS NOT OLD.relative_path
            OR NEW.cancelled_by IS NOT OLD.cancelled_by OR NEW.cancelled_at IS NOT OLD.cancelled_at
          BEGIN SELECT RAISE(ABORT, 'a cancellation is only restored, once'); END;
        CREATE TRIGGER source_cancellations_no_delete BEFORE DELETE ON source_cancellations BEGIN SELECT RAISE(ABORT, 'cancellations are kept'); END;
        """);

    /// <summary>S6.34 (H3, H6 A, ADR-0043): what Leaf Chat did (<c>agent_actions</c>: one row before each action, its end
    /// written once; no content, no search words) and whether a cloud model may read a project (<c>agent_projects</c>). The
    /// right to read is an ordinary grant in <c>project_grants</c>. Rows of <c>agent_actions</c> are removed after 90 days.</summary>
    public static readonly Migration V11 = new(11, """
        CREATE TABLE agent_projects (
          project_id TEXT NOT NULL REFERENCES projects(id),
          actor_id TEXT NOT NULL,
          cloud_allowed INTEGER NOT NULL CHECK (cloud_allowed IN (0, 1)),
          updated_at TEXT NOT NULL,
          PRIMARY KEY (project_id, actor_id)
        );
        CREATE TABLE agent_actions (
          id TEXT PRIMARY KEY,
          invocation_id TEXT NOT NULL,
          created_at TEXT NOT NULL,
          actor_id TEXT NOT NULL,
          pairing_id TEXT NOT NULL,
          project_id TEXT NULL,
          action_id TEXT NOT NULL,
          risk TEXT NOT NULL CHECK (risk IN ('R0', 'R1', 'R2', 'R3')),
          input_hmac TEXT NOT NULL,
          targets TEXT NOT NULL,
          model_id TEXT NOT NULL,
          model_location TEXT NOT NULL CHECK (model_location IN ('local', 'cloud')),
          user_initiated INTEGER NOT NULL CHECK (user_initiated IN (0, 1)),
          status TEXT NOT NULL CHECK (status IN ('started', 'succeeded', 'denied', 'failed', 'cancelled')),
          error_code TEXT NULL,
          finished_at TEXT NULL
        );
        CREATE INDEX ix_agent_actions_created ON agent_actions(created_at);
        CREATE TRIGGER agent_actions_end_once BEFORE UPDATE ON agent_actions
          WHEN OLD.status <> 'started' OR NEW.status = 'started' OR NEW.id IS NOT OLD.id OR NEW.invocation_id IS NOT OLD.invocation_id
            OR NEW.created_at IS NOT OLD.created_at OR NEW.actor_id IS NOT OLD.actor_id OR NEW.pairing_id IS NOT OLD.pairing_id
            OR NEW.project_id IS NOT OLD.project_id OR NEW.action_id IS NOT OLD.action_id OR NEW.risk IS NOT OLD.risk
            OR NEW.input_hmac IS NOT OLD.input_hmac OR NEW.targets IS NOT OLD.targets OR NEW.model_id IS NOT OLD.model_id
            OR NEW.model_location IS NOT OLD.model_location OR NEW.user_initiated IS NOT OLD.user_initiated
          BEGIN SELECT RAISE(ABORT, 'an agent action only gets its end, once'); END;
        """);

    /// <summary>S6.83w (Q3, P3, P4 A): what the project sync needs. <c>updated_at</c>: when a workspace's or a project's name,
    /// parent or archive last changed (the newer one wins on another computer; null until the first change). A project folder
    /// that came from another computer is <c>linked = 0</c> until the person picks this computer's folder for it: its
    /// <c>path</c> is then <c>unlinked:&lt;id&gt;</c> (never a real folder, so every check refuses it) and <c>name</c> is the
    /// other computer's folder name. Only the name travels, never a path.</summary>
    public static readonly Migration V12 = new(12, """
        ALTER TABLE workspaces ADD COLUMN updated_at TEXT NULL;
        ALTER TABLE projects ADD COLUMN updated_at TEXT NULL;
        ALTER TABLE project_roots ADD COLUMN linked INTEGER NOT NULL DEFAULT 1 CHECK (linked IN (0, 1));
        ALTER TABLE project_roots ADD COLUMN name TEXT NULL;
        """);

    /// <summary>VW0a (spec _handoff/VW0_EXPLORER_BASE_SPEC_zh_TW.md, W1, W2, W4, W8 A): every file and folder of a project
    /// gets a Leaf ID that stays through 改名 and 搬移 (<c>file_assets</c>; what happened to it in <c>file_asset_events</c>,
    /// append only), also a file outside the project folders (a reference: no root, a full path). <c>file_operations</c>
    /// also keeps newfile, delete, delete_forever and restore: SQLite cannot change a CHECK, so the table is made again and
    /// every row copied over in its order; its two guards come back.</summary>
    public static readonly Migration V13 = new(13, """
        DROP TRIGGER file_operations_append_only;
        DROP TRIGGER file_operations_no_delete;
        CREATE TABLE file_operations_v13 (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          actor_id TEXT NOT NULL,
          actor_type TEXT NOT NULL CHECK (actor_type IN ('user', 'agent', 'service_worker', 'guest')),
          action TEXT NOT NULL CHECK (action IN ('mkdir', 'rename', 'copy', 'move', 'root_access', 'newfile', 'delete', 'delete_forever', 'restore')),
          root_id TEXT NOT NULL REFERENCES project_roots(id),
          path TEXT NOT NULL,
          target_root_id TEXT NULL REFERENCES project_roots(id),
          target_path TEXT NULL,
          sha256 TEXT NULL CHECK (sha256 IS NULL OR length(sha256) = 64),
          detail TEXT NULL,
          result TEXT NOT NULL,
          created_at TEXT NOT NULL
        );
        INSERT INTO file_operations_v13 (id, project_id, actor_id, actor_type, action, root_id, path, target_root_id, target_path, sha256, detail, result, created_at)
          SELECT id, project_id, actor_id, actor_type, action, root_id, path, target_root_id, target_path, sha256, detail, result, created_at
          FROM file_operations ORDER BY rowid;
        DROP TABLE file_operations;
        ALTER TABLE file_operations_v13 RENAME TO file_operations;
        CREATE INDEX ix_file_operations_project ON file_operations(project_id, created_at);
        CREATE TRIGGER file_operations_append_only BEFORE UPDATE ON file_operations
          BEGIN SELECT RAISE(ABORT, 'file operation records are append only'); END;
        CREATE TRIGGER file_operations_no_delete BEFORE DELETE ON file_operations BEGIN SELECT RAISE(ABORT, 'file operation records are kept'); END;
        CREATE TABLE file_assets (
          id TEXT PRIMARY KEY,
          project_id TEXT NOT NULL REFERENCES projects(id),
          root_id TEXT NULL REFERENCES project_roots(id),
          rel_path TEXT NULL COLLATE NOCASE,
          full_path TEXT NULL COLLATE NOCASE,
          is_folder INTEGER NOT NULL CHECK (is_folder IN (0, 1)),
          volume TEXT NULL,
          file_index TEXT NULL,
          byte_length INTEGER NOT NULL,
          modified_at TEXT NOT NULL,
          sha256 TEXT NULL CHECK (sha256 IS NULL OR length(sha256) = 64),
          state TEXT NOT NULL CHECK (state IN ('ok', 'moved', 'changed', 'missing')),
          version_group TEXT NULL,
          created_at TEXT NOT NULL,
          updated_at TEXT NOT NULL,
          CHECK ((root_id IS NULL) = (rel_path IS NULL)),
          CHECK ((root_id IS NULL) = (full_path IS NOT NULL))
        );
        CREATE INDEX ix_file_assets_project ON file_assets(project_id);
        CREATE INDEX ix_file_assets_place ON file_assets(root_id, rel_path);
        CREATE INDEX ix_file_assets_index ON file_assets(volume, file_index);
        CREATE TABLE file_asset_events (
          id TEXT PRIMARY KEY,
          asset_id TEXT NOT NULL REFERENCES file_assets(id),
          at TEXT NOT NULL,
          kind TEXT NOT NULL CHECK (kind IN ('found', 'moved', 'renamed', 'changed', 'missing', 'relinked')),
          from_path TEXT NULL,
          to_path TEXT NULL,
          by TEXT NOT NULL CHECK (by IN ('leaf', 'watcher', 'scan'))
        );
        CREATE INDEX ix_file_asset_events_asset ON file_asset_events(asset_id, at);
        CREATE TRIGGER file_asset_events_append_only BEFORE UPDATE ON file_asset_events
          BEGIN SELECT RAISE(ABORT, 'file asset events are append only'); END;
        CREATE TRIGGER file_asset_events_no_delete BEFORE DELETE ON file_asset_events BEGIN SELECT RAISE(ABORT, 'file asset events are kept'); END;
        """);

    /// <summary>SQL: is the registration of the <c>sources</c> row <paramref name="s"/> cancelled now?</summary>
    public static string Cancelled(string s) =>
        $"EXISTS (SELECT 1 FROM source_cancellations sc WHERE sc.root_id = {s}.root_id AND sc.relative_path = {s}.relative_path AND sc.restored_at IS NULL)";

    /// <summary>SQL (S6.36, K4 A): the artifacts that wait for a review and were refused (不採用). It is kept as an event, "refused" or
    /// "restored"; the last one counts.</summary>
    public const string Refused =
        "(SELECT e.artifact_id FROM artifact_events e WHERE e.kind = 'stale' AND e.detail IN ('refused', 'restored') GROUP BY e.artifact_id " +
        "HAVING max(e.seq) = max(CASE e.detail WHEN 'refused' THEN e.seq ELSE 0 END))";

    public static readonly IReadOnlyList<Migration> All = [V1, V2, V3, V4, V5, V6, V7, V8, V9, V10, V11, V12, V13];

    public static int Latest => All[^1].Version;

    /// <summary>The database's version: 0 for a new (empty) file. Reads only.</summary>
    public static int CurrentVersion(Sqlite db)
    {
        if (db.Scalar("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'schema_migrations'") == "0")
            return 0;
        string? max = db.Scalar("SELECT max(version) FROM schema_migrations");
        return max is null ? 0 : int.Parse(max, CultureInfo.InvariantCulture);
    }

    /// <summary>Applies every version above the database's, each in one transaction. Returns the version reached.
    /// The caller has already checked the database is not newer than <paramref name="migrations"/>.</summary>
    public static int Apply(Sqlite db, IReadOnlyList<Migration> migrations, string now)
    {
        int current = CurrentVersion(db);
        foreach (var m in migrations.Where(m => m.Version > current).OrderBy(m => m.Version))
        {
            db.Transaction(() =>
            {
                if (CurrentVersion(db) >= m.Version) return 0;
                db.Script("CREATE TABLE IF NOT EXISTS schema_migrations (version INTEGER PRIMARY KEY, applied_at TEXT NOT NULL);");
                db.Script(m.Sql);
                db.Execute("INSERT INTO schema_migrations (version, applied_at) VALUES (?, ?)", m.Version, now);
                return 0;
            });
        }
        return CurrentVersion(db);
    }
}
