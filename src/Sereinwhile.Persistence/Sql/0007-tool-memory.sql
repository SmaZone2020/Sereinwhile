-- SW-0075 opt-in model tool-calling and reviewed memory extraction.
-- PostgreSQL 18. Forward-only; apply as one transaction. Existing rows default
-- to both new autonomy flags off. No prompt, response, private reasoning,
-- credential or tool argument/result content is stored here.
BEGIN;

ALTER TABLE sereinwhile.agent_autonomy_setting
    ADD COLUMN IF NOT EXISTS tool_calling boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS memory_extraction boolean NOT NULL DEFAULT false;

CREATE TABLE IF NOT EXISTS sereinwhile.tool_call_run (
    owner_user_id text        NOT NULL,
    agent_id      uuid        NOT NULL,
    run_id        uuid        NOT NULL,
    command_id    text        NOT NULL,
    task_id       uuid        NOT NULL,
    state         text        NOT NULL
        CHECK (state IN ('Running', 'Completed', 'AwaitingApproval', 'Failed')),
    stop_reason   text        NULL
        CHECK (stop_reason IS NULL OR stop_reason IN ('Finished', 'MaxSteps', 'ApprovalRequired')),
    error_code    text        NULL,
    approval_id   uuid        NULL,
    steps         jsonb       NOT NULL DEFAULT '[]'::jsonb,
    version       bigint      NOT NULL DEFAULT 1 CHECK (version >= 1),
    created_at    timestamptz NOT NULL,
    updated_at    timestamptz NOT NULL,
    CONSTRAINT tool_call_run_pkey
        PRIMARY KEY (owner_user_id, agent_id, run_id),
    CONSTRAINT tool_call_run_command_uidx
        UNIQUE (owner_user_id, agent_id, command_id),
    CONSTRAINT tool_call_run_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE,
    CONSTRAINT tool_call_run_command_ck
        CHECK (char_length(command_id) BETWEEN 1 AND 128),
    CONSTRAINT tool_call_run_error_ck
        CHECK (error_code IS NULL OR char_length(error_code) BETWEEN 1 AND 128),
    CONSTRAINT tool_call_run_steps_ck
        CHECK (jsonb_typeof(steps) = 'array' AND jsonb_array_length(steps) <= 8),
    CONSTRAINT tool_call_run_time_ck
        CHECK (updated_at >= created_at)
);

CREATE INDEX IF NOT EXISTS tool_call_run_owner_time_idx
    ON sereinwhile.tool_call_run (owner_user_id, agent_id, created_at DESC, run_id DESC);

CREATE TABLE IF NOT EXISTS sereinwhile.memory_extraction_cycle (
    owner_user_id        text        NOT NULL,
    agent_id             uuid        NOT NULL,
    cycle_id             uuid        NOT NULL,
    conversation_id      uuid        NOT NULL,
    turn_id              uuid        NOT NULL,
    user_message_id      uuid        NOT NULL,
    assistant_message_id uuid        NOT NULL,
    model_provider       text        NOT NULL,
    model_id             text        NOT NULL,
    status               text        NOT NULL
        CHECK (status IN ('Succeeded', 'Failed')),
    error_code           text        NULL,
    candidate_count      integer     NOT NULL DEFAULT 0
        CHECK (candidate_count >= 0 AND candidate_count <= 5),
    created_at           timestamptz NOT NULL,
    CONSTRAINT memory_extraction_cycle_pkey
        PRIMARY KEY (owner_user_id, agent_id, cycle_id),
    CONSTRAINT memory_extraction_cycle_turn_uidx
        UNIQUE (owner_user_id, agent_id, assistant_message_id),
    CONSTRAINT memory_extraction_cycle_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE,
    CONSTRAINT memory_extraction_cycle_model_ck
        CHECK (char_length(model_provider) BETWEEN 1 AND 128
            AND char_length(model_id) BETWEEN 1 AND 128),
    CONSTRAINT memory_extraction_cycle_error_ck
        CHECK (error_code IS NULL OR char_length(error_code) BETWEEN 1 AND 128)
);

CREATE INDEX IF NOT EXISTS memory_extraction_cycle_owner_time_idx
    ON sereinwhile.memory_extraction_cycle (owner_user_id, agent_id, created_at DESC);

CREATE TABLE IF NOT EXISTS sereinwhile.memory_extraction_candidate (
    owner_user_id        text             NOT NULL,
    agent_id             uuid             NOT NULL,
    candidate_id         uuid             NOT NULL,
    cycle_id             uuid             NOT NULL,
    subject              text             NOT NULL,
    predicate            text             NOT NULL,
    value                text             NOT NULL,
    confidence           double precision NOT NULL
        CHECK (confidence >= 0 AND confidence <= 1),
    status               text             NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending', 'Accepted', 'Rejected')),
    source_conversation_id uuid           NOT NULL,
    source_user_message_id uuid           NOT NULL,
    source_assistant_message_id uuid      NOT NULL,
    model_provider       text             NOT NULL,
    model_id             text             NOT NULL,
    created_at           timestamptz      NOT NULL,
    reviewed_at          timestamptz      NULL,
    reviewed_by          text             NULL,
    committed_memory_id  uuid             NULL,
    CONSTRAINT memory_extraction_candidate_pkey
        PRIMARY KEY (owner_user_id, agent_id, candidate_id),
    CONSTRAINT memory_extraction_candidate_cycle_fk
        FOREIGN KEY (owner_user_id, agent_id, cycle_id)
        REFERENCES sereinwhile.memory_extraction_cycle (owner_user_id, agent_id, cycle_id)
        ON DELETE CASCADE,
    CONSTRAINT memory_extraction_candidate_agent_fk
        FOREIGN KEY (owner_user_id, agent_id)
        REFERENCES sereinwhile.agent_instance (owner_user_id, agent_id) ON DELETE CASCADE,
    CONSTRAINT memory_extraction_candidate_text_ck
        CHECK (char_length(subject) BETWEEN 1 AND 256
            AND char_length(predicate) BETWEEN 1 AND 256
            AND char_length(value) BETWEEN 1 AND 2000),
    CONSTRAINT memory_extraction_candidate_model_ck
        CHECK (char_length(model_provider) BETWEEN 1 AND 128
            AND char_length(model_id) BETWEEN 1 AND 128),
    CONSTRAINT memory_extraction_candidate_review_ck
        CHECK (reviewed_by IS NULL OR char_length(reviewed_by) BETWEEN 1 AND 128)
);

CREATE INDEX IF NOT EXISTS memory_extraction_candidate_pending_idx
    ON sereinwhile.memory_extraction_candidate (owner_user_id, agent_id, status, created_at DESC, candidate_id DESC);

COMMIT;
