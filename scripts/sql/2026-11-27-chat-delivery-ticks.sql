-- 7Pi Chat: delivery ticks (two grey ticks) migration.
-- Run ONCE on 10.10.1.153 as a MySQL admin (for example root) BEFORE installing the chat
-- service build that includes delivery ticks. The chat app account has no ALTER privilege.
-- Safe to re-run: it only adds the column if it is missing.

USE sevenpi_chat;

SET @has_column := (
    SELECT COUNT(*) FROM information_schema.COLUMNS
    WHERE TABLE_SCHEMA = 'sevenpi_chat'
      AND TABLE_NAME = 'chat_conversation_members'
      AND COLUMN_NAME = 'last_delivered_message_id');

SET @ddl := IF(@has_column = 0,
    'ALTER TABLE chat_conversation_members ADD COLUMN last_delivered_message_id BIGINT UNSIGNED NOT NULL DEFAULT 0 AFTER last_read_message_id',
    'SELECT ''last_delivered_message_id already exists'' AS info');
PREPARE stmt FROM @ddl;
EXECUTE stmt;
DEALLOCATE PREPARE stmt;

-- Anything already read was obviously delivered.
UPDATE chat_conversation_members
SET last_delivered_message_id = GREATEST(last_delivered_message_id, last_read_message_id);

SELECT COUNT(*) AS members, SUM(last_delivered_message_id > 0) AS with_delivery
FROM chat_conversation_members;
