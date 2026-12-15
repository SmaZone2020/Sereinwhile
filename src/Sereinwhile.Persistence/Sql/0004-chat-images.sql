-- SW-0061 durable owner/Agent/conversation/message-scoped user image attachments.
-- PostgreSQL 18. Forward-only; apply as one transaction. Only decoded bytes for
-- validated PNG/JPEG/WebP/GIF inputs with a hard byte cap are stored here; this
-- table never stores credentials or provider secrets.
BEGIN;

CREATE SCHEMA IF NOT EXISTS sereinwhile;

CREATE TABLE IF NOT EXISTS sereinwhile.chat_message_image (
    owner_user_id   text    NOT NULL,
    agent_id        uuid    NOT NULL,
    conversation_id uuid    NOT NULL,
    message_id      uuid    NOT NULL,
    image_id        uuid    NOT NULL,
    ordinal         integer NOT NULL,
    media_type      text    NOT NULL,
    byte_length     integer NOT NULL,
    sha256          text    NOT NULL,
    data            bytea   NOT NULL,
    CONSTRAINT chat_message_image_pkey PRIMARY KEY
        (owner_user_id, agent_id, conversation_id, message_id, image_id),
    CONSTRAINT chat_message_image_message_ordinal_key UNIQUE
        (owner_user_id, agent_id, conversation_id, message_id, ordinal),
    CONSTRAINT chat_message_image_ordinal_ck CHECK (ordinal >= 0 AND ordinal < 4),
    CONSTRAINT chat_message_image_media_type_ck
        CHECK (media_type IN ('image/png', 'image/jpeg', 'image/webp', 'image/gif')),
    CONSTRAINT chat_message_image_byte_length_ck
        CHECK (byte_length > 0 AND byte_length <= 1500000 AND octet_length(data) = byte_length),
    CONSTRAINT chat_message_image_sha256_ck CHECK (char_length(sha256) = 64),
    CONSTRAINT chat_message_image_message_fk FOREIGN KEY
        (owner_user_id, agent_id, conversation_id, message_id)
        REFERENCES sereinwhile.chat_message
            (owner_user_id, agent_id, conversation_id, message_id)
        ON DELETE CASCADE
);

COMMIT;
