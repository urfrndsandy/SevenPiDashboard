using System.Security.Cryptography;
using System.Text;
using System.Data.Common;
using MySql.Data.MySqlClient;
using SevenPi.ChatService.Models;

namespace SevenPi.ChatService.Services;

public sealed class ChatStore(ChatConfiguration configuration, ChatPresenceRegistry presence)
{
    private string ConnectionString => configuration.LoadChatConnectionString();

    // Delivery ticks need chat_conversation_members.last_delivered_message_id. The app account
    // cannot ALTER tables, so until an admin runs scripts/sql/2026-11-27-chat-delivery-ticks.sql
    // the service runs without delivery tracking (re-checked every minute, no restart needed).
    private volatile bool _deliveryColumnReady;
    private long _lastDeliveryCheckUtcTicks;

    public bool DeliveryTicksEnabled => _deliveryColumnReady;

    public async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        var statements = new[]
        {
            @"
CREATE TABLE IF NOT EXISTS chat_conversations (
    conversation_id CHAR(36) NOT NULL PRIMARY KEY,
    conversation_type ENUM('direct','group') NOT NULL,
    title VARCHAR(120) NULL,
    direct_key CHAR(64) NULL,
    created_by VARCHAR(64) NOT NULL,
    created_at_utc DATETIME(6) NOT NULL,
    UNIQUE KEY uq_chat_direct_key (direct_key)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
            @"
CREATE TABLE IF NOT EXISTS chat_conversation_members (
    conversation_id CHAR(36) NOT NULL,
    employee_id VARCHAR(64) NOT NULL,
    display_name VARCHAR(160) NOT NULL,
    joined_at_utc DATETIME(6) NOT NULL,
    last_read_message_id BIGINT UNSIGNED NOT NULL DEFAULT 0,
    PRIMARY KEY (conversation_id, employee_id),
    KEY ix_chat_members_employee (employee_id, conversation_id),
    CONSTRAINT fk_chat_member_conversation FOREIGN KEY (conversation_id)
        REFERENCES chat_conversations(conversation_id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
            @"
CREATE TABLE IF NOT EXISTS chat_messages (
    message_id BIGINT UNSIGNED NOT NULL AUTO_INCREMENT PRIMARY KEY,
    conversation_id CHAR(36) NOT NULL,
    sender_employee_id VARCHAR(64) NOT NULL,
    sender_display_name VARCHAR(160) NOT NULL,
    body TEXT NOT NULL,
    sent_at_utc DATETIME(6) NOT NULL,
    KEY ix_chat_messages_conversation (conversation_id, message_id),
    CONSTRAINT fk_chat_message_conversation FOREIGN KEY (conversation_id)
        REFERENCES chat_conversations(conversation_id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
            // Attachments live in their own table (one per message) because the app account can
            // CREATE tables but cannot ALTER chat_messages.
            @"
CREATE TABLE IF NOT EXISTS chat_attachments (
    attachment_id CHAR(36) NOT NULL PRIMARY KEY,
    message_id BIGINT UNSIGNED NOT NULL,
    conversation_id CHAR(36) NOT NULL,
    file_name VARCHAR(255) NOT NULL,
    content_type VARCHAR(127) NOT NULL,
    size_bytes BIGINT UNSIGNED NOT NULL,
    storage_path VARCHAR(400) NOT NULL,
    created_at_utc DATETIME(6) NOT NULL,
    UNIQUE KEY uq_chat_attachment_message (message_id),
    KEY ix_chat_attachments_conversation (conversation_id),
    CONSTRAINT fk_chat_attachment_message FOREIGN KEY (message_id)
        REFERENCES chat_messages(message_id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;",
            // Edited text lives in its own table for the same reason (no ALTER on chat_messages).
            // The original body stays in chat_messages untouched.
            @"
CREATE TABLE IF NOT EXISTS chat_message_edits (
    message_id BIGINT UNSIGNED NOT NULL PRIMARY KEY,
    conversation_id CHAR(36) NOT NULL,
    body TEXT NOT NULL,
    edited_at_utc DATETIME(6) NOT NULL,
    edit_count INT UNSIGNED NOT NULL DEFAULT 1,
    KEY ix_chat_message_edits_conversation (conversation_id),
    CONSTRAINT fk_chat_edit_message FOREIGN KEY (message_id)
        REFERENCES chat_messages(message_id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;"
        };

        foreach (var statement in statements)
        {
            await using var command = new MySqlCommand(statement, connection) { CommandTimeout = 60 };
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        // Delivery ticks were added after the first release. Try to migrate in place; if the account
        // lacks ALTER, keep running without delivery tracking instead of failing.
        if (!await DeliveryColumnExistsAsync(connection, cancellationToken))
        {
            try
            {
                await using var alter = new MySqlCommand(@"
ALTER TABLE chat_conversation_members
    ADD COLUMN last_delivered_message_id BIGINT UNSIGNED NOT NULL DEFAULT 0 AFTER last_read_message_id;", connection) { CommandTimeout = 120 };
                await alter.ExecuteNonQueryAsync(cancellationToken);

                // Anything already read was obviously delivered.
                await using var backfill = new MySqlCommand(
                    "UPDATE chat_conversation_members SET last_delivered_message_id = last_read_message_id;", connection);
                await backfill.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (MySqlException)
            {
                // No ALTER privilege: an admin runs the migration script; DeliveryReadyAsync notices it.
            }
        }

        _deliveryColumnReady = await DeliveryColumnExistsAsync(connection, cancellationToken);
        Interlocked.Exchange(ref _lastDeliveryCheckUtcTicks, DateTime.UtcNow.Ticks);
    }

    private static async Task<bool> DeliveryColumnExistsAsync(MySqlConnection connection, CancellationToken cancellationToken)
    {
        await using var exists = new MySqlCommand(@"
SELECT COUNT(*) FROM information_schema.COLUMNS
WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'chat_conversation_members' AND COLUMN_NAME = 'last_delivered_message_id';", connection);
        return Convert.ToInt64(await exists.ExecuteScalarAsync(cancellationToken)) > 0;
    }

    private async Task<bool> DeliveryReadyAsync(MySqlConnection connection, CancellationToken cancellationToken)
    {
        if (_deliveryColumnReady)
        {
            return true;
        }

        var last = Interlocked.Read(ref _lastDeliveryCheckUtcTicks);
        if (DateTime.UtcNow.Ticks - last < TimeSpan.FromMinutes(1).Ticks
            || Interlocked.CompareExchange(ref _lastDeliveryCheckUtcTicks, DateTime.UtcNow.Ticks, last) != last)
        {
            return false;
        }

        _deliveryColumnReady = await DeliveryColumnExistsAsync(connection, cancellationToken);
        return _deliveryColumnReady;
    }

    /// <summary>
    /// Marks every conversation of this employee as delivered up to its newest message (their
    /// dashboard just connected, so it has access to everything). Returns only the receipts that
    /// moved forward, for broadcasting to the senders.
    /// </summary>
    public async Task<IReadOnlyList<ChatDeliveryReceiptDto>> MarkAllDeliveredAsync(string employeeId, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        var receipts = new List<ChatDeliveryReceiptDto>();
        if (!await DeliveryReadyAsync(connection, cancellationToken))
        {
            return receipts;
        }

        await using (var pending = new MySqlCommand(@"
SELECT m.conversation_id, latest.max_id
FROM chat_conversation_members m
JOIN (SELECT conversation_id, MAX(message_id) AS max_id FROM chat_messages GROUP BY conversation_id) latest
  ON latest.conversation_id = m.conversation_id
WHERE m.employee_id = @employeeId AND m.last_delivered_message_id < latest.max_id;", connection))
        {
            pending.Parameters.AddWithValue("@employeeId", employeeId);
            await using var reader = await pending.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                receipts.Add(new ChatDeliveryReceiptDto(
                    ReadString(reader, "conversation_id"),
                    employeeId,
                    Convert.ToInt64(reader["max_id"])));
            }
        }

        foreach (var receipt in receipts)
        {
            await using var update = new MySqlCommand(@"
UPDATE chat_conversation_members
SET last_delivered_message_id = GREATEST(last_delivered_message_id, @messageId)
WHERE conversation_id = @conversationId AND employee_id = @employeeId;", connection);
            update.Parameters.AddWithValue("@messageId", receipt.LastDeliveredMessageId);
            update.Parameters.AddWithValue("@conversationId", receipt.ConversationId);
            update.Parameters.AddWithValue("@employeeId", employeeId);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        return receipts;
    }

    public async Task<IReadOnlyList<string>> GetConversationIdsAsync(string employeeId, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(
            "SELECT conversation_id FROM chat_conversation_members WHERE employee_id = @employeeId",
            connection);
        command.Parameters.AddWithValue("@employeeId", employeeId);
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            // MySql.Data returns CHAR(36) columns as System.Guid, so GetString() throws here.
            // ReadString() converts whatever the driver returns ("D" format, same as everywhere else).
            ids.Add(ReadString(reader, "conversation_id"));
        }

        return ids;
    }

    public async Task<IReadOnlyList<ChatConversationDto>> GetConversationsAsync(string employeeId, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(@"
SELECT c.conversation_id, c.conversation_type, COALESCE(c.title, '') AS title,
       COALESCE((SELECT GROUP_CONCAT(m.display_name ORDER BY m.display_name SEPARATOR ', ')
                 FROM chat_conversation_members m
                 WHERE m.conversation_id = c.conversation_id AND m.employee_id <> @employeeId), '') AS participants,
       COALESCE((SELECT GROUP_CONCAT(m.employee_id SEPARATOR ',')
                 FROM chat_conversation_members m
                 WHERE m.conversation_id = c.conversation_id AND m.employee_id <> @employeeId), '') AS participant_ids,
       (SELECT CASE WHEN COALESCE(edit.body, msg.body) <> '' THEN COALESCE(edit.body, msg.body)
                    ELSE CONCAT('📎 ', COALESCE((SELECT att.file_name FROM chat_attachments att WHERE att.message_id = msg.message_id LIMIT 1), 'Attachment')) END
        FROM chat_messages msg LEFT JOIN chat_message_edits edit ON edit.message_id = msg.message_id
        WHERE msg.conversation_id = c.conversation_id ORDER BY msg.message_id DESC LIMIT 1) AS last_message,
       (SELECT msg.sent_at_utc FROM chat_messages msg WHERE msg.conversation_id = c.conversation_id ORDER BY msg.message_id DESC LIMIT 1) AS last_message_at,
       (SELECT COUNT(*) FROM chat_messages unread
        WHERE unread.conversation_id = c.conversation_id
          AND unread.message_id > mine.last_read_message_id
          AND unread.sender_employee_id <> @employeeId) AS unread_count,
       mine.last_read_message_id
FROM chat_conversation_members mine
JOIN chat_conversations c ON c.conversation_id = mine.conversation_id
WHERE mine.employee_id = @employeeId
ORDER BY COALESCE(last_message_at, c.created_at_utc) DESC;", connection);
        command.Parameters.AddWithValue("@employeeId", employeeId);

        var conversations = new List<ChatConversationDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = ReadString(reader, "conversation_id");
            var isGroup = ReadString(reader, "conversation_type") == "group";
            var title = ReadString(reader, "title");
            var participants = ReadString(reader, "participants");
            if (title.Length == 0)
            {
                title = participants.Length == 0 ? (isGroup ? "Group chat" : "Direct chat") : participants;
            }

            var participantIds = ReadString(reader, "participant_ids").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var lastMessageAtOrdinal = reader.GetOrdinal("last_message_at");
            DateTime? sentAt = reader.IsDBNull(lastMessageAtOrdinal) ? null : DateTime.SpecifyKind(reader.GetDateTime(lastMessageAtOrdinal), DateTimeKind.Utc);
            conversations.Add(new ChatConversationDto(
                id,
                isGroup,
                title,
                participants,
                ReadString(reader, "last_message"),
                sentAt,
                Convert.ToInt32(reader["unread_count"]),
                participantIds.Any(presence.IsOnline),
                Convert.ToInt64(reader["last_read_message_id"]),
                participantIds));
        }

        return conversations;
    }

    public async Task<string> CreateConversationAsync(
        EmployeeRecord creator,
        bool isGroup,
        string? title,
        IReadOnlyList<EmployeeRecord> recipients,
        CancellationToken cancellationToken)
    {
        var participants = recipients.Append(creator).DistinctBy(employee => employee.EmployeeId).OrderBy(employee => employee.EmployeeId, StringComparer.Ordinal).ToArray();
        var directKey = isGroup ? null : MakeDirectKey(participants);
        if (directKey != null)
        {
            var existingId = await FindDirectConversationAsync(directKey, cancellationToken);
            if (existingId != null)
            {
                return existingId;
            }
        }

        var id = Guid.NewGuid().ToString("D");
        var now = DateTime.UtcNow;
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            await using (var command = new MySqlCommand(@"
INSERT INTO chat_conversations (conversation_id, conversation_type, title, direct_key, created_by, created_at_utc)
VALUES (@id, @type, @title, @directKey, @createdBy, @createdAt);", connection, transaction))
            {
                command.Parameters.AddWithValue("@id", id);
                command.Parameters.AddWithValue("@type", isGroup ? "group" : "direct");
                command.Parameters.AddWithValue("@title", string.IsNullOrWhiteSpace(title) ? DBNull.Value : title.Trim());
                command.Parameters.AddWithValue("@directKey", directKey == null ? DBNull.Value : directKey);
                command.Parameters.AddWithValue("@createdBy", creator.EmployeeId);
                command.Parameters.AddWithValue("@createdAt", now);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var participant in participants)
            {
                await using var command = new MySqlCommand(@"
INSERT INTO chat_conversation_members (conversation_id, employee_id, display_name, joined_at_utc)
VALUES (@conversationId, @employeeId, @displayName, @joinedAt);", connection, transaction);
                command.Parameters.AddWithValue("@conversationId", id);
                command.Parameters.AddWithValue("@employeeId", participant.EmployeeId);
                command.Parameters.AddWithValue("@displayName", participant.DisplayName);
                command.Parameters.AddWithValue("@joinedAt", now);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
            return id;
        }
        catch (MySqlException ex) when (directKey != null && ex.Number == 1062)
        {
            await transaction.RollbackAsync(cancellationToken);
            return await FindDirectConversationAsync(directKey, cancellationToken)
                ?? throw new InvalidOperationException("Could not resolve the existing direct conversation.", ex);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task<IReadOnlyList<string>> GetOtherMemberIdsAsync(string conversationId, string employeeId, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(@"
SELECT employee_id FROM chat_conversation_members
WHERE conversation_id = @conversationId AND employee_id <> @employeeId;", connection);
        command.Parameters.AddWithValue("@conversationId", conversationId);
        command.Parameters.AddWithValue("@employeeId", employeeId);
        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            ids.Add(ReadString(reader, "employee_id"));
        }

        return ids;
    }

    public async Task<bool> IsMemberAsync(string conversationId, string employeeId, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(@"
SELECT 1 FROM chat_conversation_members WHERE conversation_id = @conversationId AND employee_id = @employeeId LIMIT 1;", connection);
        command.Parameters.AddWithValue("@conversationId", conversationId);
        command.Parameters.AddWithValue("@employeeId", employeeId);
        return await command.ExecuteScalarAsync(cancellationToken) != null;
    }

    public async Task<IReadOnlyList<ChatMessageDto>> GetMessagesAsync(
        string conversationId,
        string employeeId,
        long? beforeMessageId,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using (var membership = new MySqlCommand(
            "SELECT 1 FROM chat_conversation_members WHERE conversation_id = @conversationId AND employee_id = @employeeId LIMIT 1;",
            connection))
        {
            membership.Parameters.AddWithValue("@conversationId", conversationId);
            membership.Parameters.AddWithValue("@employeeId", employeeId);
            if (await membership.ExecuteScalarAsync(cancellationToken) == null)
            {
                throw new UnauthorizedAccessException("You are not a member of this conversation.");
            }
        }

        // Without the delivery column, "delivered" falls back to "read".
        var deliveredExpression = await DeliveryReadyAsync(connection, cancellationToken)
            ? "GREATEST(receivers.last_delivered_message_id, receivers.last_read_message_id) >= msg.message_id"
            : "receivers.last_read_message_id >= msg.message_id";
        var query = (beforeMessageId.HasValue
            ? @"SELECT msg.message_id, msg.conversation_id, msg.sender_employee_id, msg.sender_display_name,
                       COALESCE(edit.body, msg.body) AS body, msg.sent_at_utc, edit.edited_at_utc,
                       att.attachment_id, att.file_name AS attachment_name, att.size_bytes AS attachment_size, att.content_type AS attachment_type,
                       (SELECT COUNT(*) FROM chat_conversation_members readers
                        WHERE readers.conversation_id = msg.conversation_id
                          AND readers.employee_id <> msg.sender_employee_id
                          AND readers.last_read_message_id >= msg.message_id) AS read_by_count,
                       (SELECT COUNT(*) FROM chat_conversation_members receivers
                        WHERE receivers.conversation_id = msg.conversation_id
                          AND receivers.employee_id <> msg.sender_employee_id
                          AND {DeliveredExpression}) AS delivered_count,
                       (SELECT COUNT(*) FROM chat_conversation_members recipients
                        WHERE recipients.conversation_id = msg.conversation_id
                          AND recipients.employee_id <> msg.sender_employee_id) AS recipient_count
                FROM chat_messages msg
                LEFT JOIN chat_attachments att ON att.message_id = msg.message_id
                LEFT JOIN chat_message_edits edit ON edit.message_id = msg.message_id
                WHERE msg.conversation_id = @conversationId AND msg.message_id < @beforeId
                ORDER BY msg.message_id DESC LIMIT @pageSize;"
            : @"SELECT msg.message_id, msg.conversation_id, msg.sender_employee_id, msg.sender_display_name,
                       COALESCE(edit.body, msg.body) AS body, msg.sent_at_utc, edit.edited_at_utc,
                       att.attachment_id, att.file_name AS attachment_name, att.size_bytes AS attachment_size, att.content_type AS attachment_type,
                       (SELECT COUNT(*) FROM chat_conversation_members readers
                        WHERE readers.conversation_id = msg.conversation_id
                          AND readers.employee_id <> msg.sender_employee_id
                          AND readers.last_read_message_id >= msg.message_id) AS read_by_count,
                       (SELECT COUNT(*) FROM chat_conversation_members receivers
                        WHERE receivers.conversation_id = msg.conversation_id
                          AND receivers.employee_id <> msg.sender_employee_id
                          AND {DeliveredExpression}) AS delivered_count,
                       (SELECT COUNT(*) FROM chat_conversation_members recipients
                        WHERE recipients.conversation_id = msg.conversation_id
                          AND recipients.employee_id <> msg.sender_employee_id) AS recipient_count
                FROM chat_messages msg
                LEFT JOIN chat_attachments att ON att.message_id = msg.message_id
                LEFT JOIN chat_message_edits edit ON edit.message_id = msg.message_id
                WHERE msg.conversation_id = @conversationId
                ORDER BY msg.message_id DESC LIMIT @pageSize;").Replace("{DeliveredExpression}", deliveredExpression);

        await using var command = new MySqlCommand(query, connection);
        command.Parameters.AddWithValue("@conversationId", conversationId);
        command.Parameters.AddWithValue("@pageSize", configuration.MessageHistoryPageSize);
        if (beforeMessageId.HasValue)
        {
            command.Parameters.AddWithValue("@beforeId", beforeMessageId.Value);
        }

        var messages = new List<ChatMessageDto>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            messages.Add(new ChatMessageDto(
                Convert.ToInt64(reader.GetValue(reader.GetOrdinal("message_id"))),
                ReadString(reader, "conversation_id"),
                ReadString(reader, "sender_employee_id"),
                ReadString(reader, "sender_display_name"),
                ReadString(reader, "body"),
                DateTime.SpecifyKind(reader.GetDateTime(reader.GetOrdinal("sent_at_utc")), DateTimeKind.Utc),
                Convert.ToInt32(reader["read_by_count"]),
                Convert.ToInt32(reader["delivered_count"]),
                Convert.ToInt32(reader["recipient_count"]),
                NullIfEmpty(ReadString(reader, "attachment_id")),
                NullIfEmpty(ReadString(reader, "attachment_name")),
                reader["attachment_size"] == DBNull.Value ? 0 : Convert.ToInt64(reader["attachment_size"]),
                NullIfEmpty(ReadString(reader, "attachment_type")),
                reader["edited_at_utc"] is DateTime editedAt ? DateTime.SpecifyKind(editedAt, DateTimeKind.Utc) : null));
        }

        messages.Reverse();
        return messages;
    }

    public async Task<ChatMessageDto> SendMessageAsync(
        string conversationId,
        SessionIdentity sender,
        string body,
        CancellationToken cancellationToken,
        ChatAttachmentInfo? attachment = null)
    {
        // A file can be sent on its own; text-only messages need some text.
        if (string.IsNullOrWhiteSpace(body) && attachment == null)
        {
            throw new ArgumentException("Enter a message before sending.", nameof(body));
        }

        var content = (body ?? string.Empty).Trim();
        if (content.Length > configuration.MaxMessageLength)
        {
            throw new ArgumentException($"Messages are limited to {configuration.MaxMessageLength} characters.", nameof(body));
        }

        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        var sentAt = DateTime.UtcNow;
        long id;
        await using (var command = new MySqlCommand(@"
INSERT INTO chat_messages (conversation_id, sender_employee_id, sender_display_name, body, sent_at_utc)
SELECT @conversationId, @employeeId, @displayName, @body, @sentAt
WHERE EXISTS (
    SELECT 1 FROM chat_conversation_members
    WHERE conversation_id = @conversationId AND employee_id = @employeeId
);", connection))
        {
            command.Parameters.AddWithValue("@conversationId", conversationId);
            command.Parameters.AddWithValue("@employeeId", sender.EmployeeId);
            command.Parameters.AddWithValue("@displayName", sender.DisplayName);
            command.Parameters.AddWithValue("@body", content);
            command.Parameters.AddWithValue("@sentAt", sentAt);
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
            {
                throw new UnauthorizedAccessException("You are not a member of this conversation.");
            }

            id = command.LastInsertedId;
        }

        if (attachment != null)
        {
            await using var attach = new MySqlCommand(@"
INSERT INTO chat_attachments (attachment_id, message_id, conversation_id, file_name, content_type, size_bytes, storage_path, created_at_utc)
VALUES (@attachmentId, @messageId, @conversationId, @fileName, @contentType, @size, @path, @createdAt);", connection);
            attach.Parameters.AddWithValue("@attachmentId", attachment.AttachmentId);
            attach.Parameters.AddWithValue("@messageId", id);
            attach.Parameters.AddWithValue("@conversationId", conversationId);
            attach.Parameters.AddWithValue("@fileName", attachment.FileName);
            attach.Parameters.AddWithValue("@contentType", attachment.ContentType);
            attach.Parameters.AddWithValue("@size", attachment.SizeBytes);
            attach.Parameters.AddWithValue("@path", attachment.StoragePath);
            attach.Parameters.AddWithValue("@createdAt", sentAt);
            try
            {
                await attach.ExecuteNonQueryAsync(cancellationToken);
            }
            catch
            {
                // Do not leave a blank message behind if the attachment row could not be written.
                await using var undo = new MySqlCommand("DELETE FROM chat_messages WHERE message_id = @messageId;", connection);
                undo.Parameters.AddWithValue("@messageId", id);
                await undo.ExecuteNonQueryAsync(CancellationToken.None);
                throw;
            }
        }

        // Recipients whose dashboard is connected right now receive this message over the hub
        // immediately, so it counts as delivered to them (two grey ticks).
        var recipients = new List<string>();
        await using (var members = new MySqlCommand(@"
SELECT employee_id FROM chat_conversation_members
WHERE conversation_id = @conversationId AND employee_id <> @employeeId;", connection))
        {
            members.Parameters.AddWithValue("@conversationId", conversationId);
            members.Parameters.AddWithValue("@employeeId", sender.EmployeeId);
            await using var reader = await members.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                recipients.Add(ReadString(reader, "employee_id"));
            }
        }

        var deliveredNow = recipients.Where(presence.IsOnline).ToList();
        var persistDelivery = await DeliveryReadyAsync(connection, cancellationToken);
        foreach (var recipientId in persistDelivery ? deliveredNow : new List<string>())
        {
            await using var delivered = new MySqlCommand(@"
UPDATE chat_conversation_members
SET last_delivered_message_id = GREATEST(last_delivered_message_id, @messageId)
WHERE conversation_id = @conversationId AND employee_id = @employeeId;", connection);
            delivered.Parameters.AddWithValue("@messageId", id);
            delivered.Parameters.AddWithValue("@conversationId", conversationId);
            delivered.Parameters.AddWithValue("@employeeId", recipientId);
            await delivered.ExecuteNonQueryAsync(cancellationToken);
        }

        return new ChatMessageDto(
            id, conversationId, sender.EmployeeId, sender.DisplayName, content, sentAt, 0, deliveredNow.Count, recipients.Count,
            attachment?.AttachmentId, attachment?.FileName, attachment?.SizeBytes ?? 0, attachment?.ContentType);
    }

    /// <summary>
    /// Replaces the text of one of the editor's own messages. A message with a file may have its
    /// caption cleared; a text-only message must keep some text.
    /// </summary>
    public async Task<ChatMessageEditDto> EditMessageAsync(
        string conversationId,
        SessionIdentity editor,
        long messageId,
        string body,
        CancellationToken cancellationToken)
    {
        var content = (body ?? string.Empty).Trim();
        if (content.Length > configuration.MaxMessageLength)
        {
            throw new ArgumentException($"Messages are limited to {configuration.MaxMessageLength} characters.", nameof(body));
        }

        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using (var lookup = new MySqlCommand(@"
SELECT msg.sender_employee_id,
       EXISTS (SELECT 1 FROM chat_attachments att WHERE att.message_id = msg.message_id) AS has_attachment,
       EXISTS (SELECT 1 FROM chat_conversation_members mem
               WHERE mem.conversation_id = msg.conversation_id AND mem.employee_id = @employeeId) AS is_member
FROM chat_messages msg
WHERE msg.message_id = @messageId AND msg.conversation_id = @conversationId
LIMIT 1;", connection))
        {
            lookup.Parameters.AddWithValue("@messageId", messageId);
            lookup.Parameters.AddWithValue("@conversationId", conversationId);
            lookup.Parameters.AddWithValue("@employeeId", editor.EmployeeId);
            await using var reader = await lookup.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                throw new InvalidOperationException("That message no longer exists.");
            }

            if (Convert.ToInt64(reader["is_member"]) == 0
                || !string.Equals(ReadString(reader, "sender_employee_id"), editor.EmployeeId, StringComparison.Ordinal))
            {
                throw new UnauthorizedAccessException("You can only edit your own messages.");
            }

            if (content.Length == 0 && Convert.ToInt64(reader["has_attachment"]) == 0)
            {
                throw new ArgumentException("A message cannot be empty.", nameof(body));
            }
        }

        var editedAt = DateTime.UtcNow;
        await using (var upsert = new MySqlCommand(@"
INSERT INTO chat_message_edits (message_id, conversation_id, body, edited_at_utc, edit_count)
VALUES (@messageId, @conversationId, @body, @editedAt, 1)
ON DUPLICATE KEY UPDATE body = VALUES(body), edited_at_utc = VALUES(edited_at_utc), edit_count = edit_count + 1;", connection))
        {
            upsert.Parameters.AddWithValue("@messageId", messageId);
            upsert.Parameters.AddWithValue("@conversationId", conversationId);
            upsert.Parameters.AddWithValue("@body", content);
            upsert.Parameters.AddWithValue("@editedAt", editedAt);
            await upsert.ExecuteNonQueryAsync(cancellationToken);
        }

        return new ChatMessageEditDto(conversationId, messageId, content, editedAt);
    }

    /// <summary>Returns the attachment only if the employee is a member of its conversation.</summary>
    public async Task<ChatAttachmentInfo?> GetAttachmentForMemberAsync(string attachmentId, string employeeId, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(@"
SELECT att.attachment_id, att.conversation_id, att.file_name, att.content_type, att.size_bytes, att.storage_path
FROM chat_attachments att
JOIN chat_conversation_members mem
  ON mem.conversation_id = att.conversation_id AND mem.employee_id = @employeeId
WHERE att.attachment_id = @attachmentId
LIMIT 1;", connection);
        command.Parameters.AddWithValue("@attachmentId", attachmentId);
        command.Parameters.AddWithValue("@employeeId", employeeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new ChatAttachmentInfo(
            ReadString(reader, "attachment_id"),
            ReadString(reader, "conversation_id"),
            ReadString(reader, "file_name"),
            ReadString(reader, "content_type"),
            Convert.ToInt64(reader["size_bytes"]),
            ReadString(reader, "storage_path"));
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    public async Task<ChatReadReceiptDto?> MarkReadAsync(
        string conversationId,
        SessionIdentity reader,
        long requestedMessageId,
        CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using (var membership = new MySqlCommand(@"
SELECT 1 FROM chat_conversation_members
WHERE conversation_id = @conversationId AND employee_id = @employeeId LIMIT 1;", connection))
        {
            membership.Parameters.AddWithValue("@conversationId", conversationId);
            membership.Parameters.AddWithValue("@employeeId", reader.EmployeeId);
            if (await membership.ExecuteScalarAsync(cancellationToken) == null)
            {
                return null;
            }
        }

        var alsoDelivered = await DeliveryReadyAsync(connection, cancellationToken)
            ? ",\n    mine.last_delivered_message_id = GREATEST(mine.last_delivered_message_id, mine.last_read_message_id)"
            : string.Empty;
        await using var command = new MySqlCommand(@"
UPDATE chat_conversation_members mine
SET mine.last_read_message_id = GREATEST(
    mine.last_read_message_id,
    LEAST(@requestedMessageId, COALESCE((SELECT MAX(msg.message_id) FROM chat_messages msg WHERE msg.conversation_id = mine.conversation_id), 0)))" + alsoDelivered + @"
WHERE mine.conversation_id = @conversationId AND mine.employee_id = @employeeId;", connection);
        command.Parameters.AddWithValue("@requestedMessageId", Math.Max(0, requestedMessageId));
        command.Parameters.AddWithValue("@conversationId", conversationId);
        command.Parameters.AddWithValue("@employeeId", reader.EmployeeId);
        await command.ExecuteNonQueryAsync(cancellationToken);

        await using var current = new MySqlCommand(@"
SELECT last_read_message_id FROM chat_conversation_members
WHERE conversation_id = @conversationId AND employee_id = @employeeId LIMIT 1;", connection);
        current.Parameters.AddWithValue("@conversationId", conversationId);
        current.Parameters.AddWithValue("@employeeId", reader.EmployeeId);
        var lastRead = Convert.ToInt64(await current.ExecuteScalarAsync(cancellationToken) ?? 0L);
        return new ChatReadReceiptDto(conversationId, reader.EmployeeId, reader.DisplayName, lastRead);
    }

    private async Task<string?> FindDirectConversationAsync(string directKey, CancellationToken cancellationToken)
    {
        await using var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(
            "SELECT conversation_id FROM chat_conversations WHERE direct_key = @directKey LIMIT 1;",
            connection);
        command.Parameters.AddWithValue("@directKey", directKey);
        return (await command.ExecuteScalarAsync(cancellationToken))?.ToString();
    }

    private static string MakeDirectKey(IReadOnlyList<EmployeeRecord> participants)
    {
        var joined = string.Join('\u001f', participants.Select(participant => participant.EmployeeId));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(joined)));
    }

    private static string ReadString(DbDataReader reader, string columnName)
    {
        var value = reader[columnName];
        return value == DBNull.Value ? string.Empty : value.ToString() ?? string.Empty;
    }
}
