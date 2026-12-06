-- Runs on every startup in Development. Every batch is idempotent (safe to re-run).
-- Batches are separated by GO lines, like in SSMS.

IF SCHEMA_ID('Security') IS NULL EXEC('CREATE SCHEMA Security');
GO

IF OBJECT_ID('dbo.AppUsers') IS NULL
CREATE TABLE dbo.AppUsers
(
    UserName    nvarchar(50)  NOT NULL CONSTRAINT PK_AppUsers PRIMARY KEY,
    DisplayName nvarchar(100) NOT NULL,
    Department  nvarchar(50)  NOT NULL,
    Role        nvarchar(50)  NOT NULL
);
GO

IF OBJECT_ID('dbo.Tickets') IS NULL
CREATE TABLE dbo.Tickets
(
    Id          int IDENTITY(1001, 1) NOT NULL CONSTRAINT PK_Tickets PRIMARY KEY,
    Title       nvarchar(200)  NOT NULL,
    Description nvarchar(2000) NOT NULL,
    Category    nvarchar(50)   NOT NULL,
    Priority    nvarchar(20)   NOT NULL,
    Status      nvarchar(20)   NOT NULL CONSTRAINT DF_Tickets_Status DEFAULT N'Open',
    Department  nvarchar(50)   NOT NULL,
    CreatedBy   nvarchar(50)   NOT NULL,
    CreatedAt   datetime2(0)   NOT NULL CONSTRAINT DF_Tickets_CreatedAt DEFAULT sysutcdatetime(),
    UpdatedAt   datetime2(0)   NOT NULL CONSTRAINT DF_Tickets_UpdatedAt DEFAULT sysutcdatetime(),
    CONSTRAINT CK_Tickets_Category CHECK (Category IN (N'Network', N'Hardware', N'Software', N'AccountAccess', N'Other')),
    CONSTRAINT CK_Tickets_Priority CHECK (Priority IN (N'Low', N'Medium', N'High', N'Critical')),
    CONSTRAINT CK_Tickets_Status   CHECK (Status   IN (N'Open', N'InProgress', N'Resolved', N'Closed'))
);
GO

-- Demo data. Seeded once, before the security policy exists (the policy would block these inserts).
IF NOT EXISTS (SELECT 1 FROM dbo.AppUsers)
BEGIN
    INSERT dbo.AppUsers (UserName, DisplayName, Department, Role) VALUES
        (N'ravi', N'Ravi Kumar',  N'HR',      N'Executive'),
        (N'sara', N'Sara Ahmed',  N'Finance', N'Manager'),
        (N'omar', N'Omar Haddad', N'IT',      N'SupportAgent');

    INSERT dbo.Tickets (Title, Description, Category, Priority, Status, Department, CreatedBy, CreatedAt, UpdatedAt) VALUES
        (N'Cannot access the HR payroll portal', N'Login fails with "account locked" since this morning.', N'AccountAccess', N'High', N'Open', N'HR', N'ravi', DATEADD(day, -2, sysutcdatetime()), DATEADD(day, -2, sysutcdatetime())),
        (N'Laptop setup for new HR intern', N'New intern joins Sunday and needs a laptop with Office and VPN.', N'Hardware', N'Medium', N'InProgress', N'HR', N'ravi', DATEADD(day, -5, sysutcdatetime()), DATEADD(day, -1, sysutcdatetime())),
        (N'HR floor printer keeps jamming', N'Printer near the HR meeting room jams on every second page.', N'Hardware', N'Low', N'Resolved', N'HR', N'ravi', DATEADD(day, -9, sysutcdatetime()), DATEADD(day, -7, sysutcdatetime())),
        (N'Invoice approval screen shows error 500', N'Nobody in Finance can open invoice approvals. Month-end close is tomorrow.', N'Software', N'Critical', N'Open', N'Finance', N'sara', DATEADD(hour, -6, sysutcdatetime()), DATEADD(hour, -6, sysutcdatetime())),
        (N'VPN disconnects during month-end close', N'VPN drops every 10-15 minutes when working from home.', N'Network', N'High', N'InProgress', N'Finance', N'sara', DATEADD(day, -3, sysutcdatetime()), DATEADD(day, -1, sysutcdatetime())),
        (N'Access request for budgeting tool', N'Need read access to the 2027 budgeting workspace.', N'AccountAccess', N'Medium', N'Open', N'Finance', N'sara', DATEADD(day, -1, sysutcdatetime()), DATEADD(day, -1, sysutcdatetime())),
        (N'Renew SSL certificate for the intranet', N'Certificate expires in 14 days.', N'Software', N'Medium', N'Open', N'IT', N'omar', DATEADD(day, -4, sysutcdatetime()), DATEADD(day, -4, sysutcdatetime())),
        (N'Replace failed switch in server room', N'Switch SW-03 failed; traffic moved to SW-04 temporarily.', N'Network', N'High', N'Resolved', N'IT', N'omar', DATEADD(day, -12, sysutcdatetime()), DATEADD(day, -10, sysutcdatetime()));
END
GO

-- Row-Level Security: the database itself hides other departments' tickets.
-- The API sets SESSION_CONTEXT('Department') and SESSION_CONTEXT('Role') on every connection
-- from the signed-in user's token. IT support agents can see every department.
IF OBJECT_ID('Security.fn_TicketAccess') IS NULL
EXEC('CREATE FUNCTION Security.fn_TicketAccess(@Department nvarchar(50))
RETURNS TABLE
WITH SCHEMABINDING
AS
RETURN
    SELECT 1 AS AccessGranted
    WHERE @Department = CAST(SESSION_CONTEXT(N''Department'') AS nvarchar(50))
       OR CAST(SESSION_CONTEXT(N''Role'') AS nvarchar(50)) = N''SupportAgent''');
GO

IF NOT EXISTS (SELECT 1 FROM sys.security_policies WHERE name = N'TicketPolicy')
EXEC('CREATE SECURITY POLICY Security.TicketPolicy
    ADD FILTER PREDICATE Security.fn_TicketAccess(Department) ON dbo.Tickets,
    ADD BLOCK PREDICATE Security.fn_TicketAccess(Department) ON dbo.Tickets AFTER INSERT,
    ADD BLOCK PREDICATE Security.fn_TicketAccess(Department) ON dbo.Tickets AFTER UPDATE
    WITH (STATE = ON)');
GO

-- ===================== Phase 3: policy documents for RAG =====================

-- Department NULL = visible to everyone. Otherwise only that department (and IT support agents).
IF OBJECT_ID('dbo.Documents') IS NULL
CREATE TABLE dbo.Documents
(
    Id          int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_Documents PRIMARY KEY,
    FileName    nvarchar(260) NOT NULL CONSTRAINT UQ_Documents_FileName UNIQUE,
    Title       nvarchar(200) NOT NULL,
    Department  nvarchar(50)  NULL,
    ContentHash char(64)      NOT NULL,
    Pages       int           NOT NULL,
    IngestedAt  datetime2(0)  NOT NULL CONSTRAINT DF_Documents_IngestedAt DEFAULT sysutcdatetime()
);
GO

-- Which embedding model produced the vectors. Vectors from different models can't be compared,
-- so switching model (e.g. Ollama -> Azure OpenAI) re-embeds every document.
IF COL_LENGTH('dbo.Documents', 'EmbeddingModel') IS NULL
ALTER TABLE dbo.Documents ADD EmbeddingModel nvarchar(100) NOT NULL
    CONSTRAINT DF_Documents_EmbeddingModel DEFAULT N'ollama:nomic-embed-text';
GO

-- One row per searchable piece of text. Department is copied from the document so
-- Row-Level Security can filter chunks directly, without a join.
-- Embedding = the chunk's meaning as 768 numbers (float32), stored as bytes.
IF OBJECT_ID('dbo.DocumentChunks') IS NULL
CREATE TABLE dbo.DocumentChunks
(
    Id          int IDENTITY(1, 1) NOT NULL CONSTRAINT PK_DocumentChunks PRIMARY KEY,
    DocumentId  int            NOT NULL CONSTRAINT FK_DocumentChunks_Documents REFERENCES dbo.Documents(Id) ON DELETE CASCADE,
    Department  nvarchar(50)   NULL,
    PageNumber  int            NOT NULL,
    ChunkIndex  int            NOT NULL,
    Content     nvarchar(max)  NOT NULL,
    Embedding   varbinary(max) NOT NULL
);
GO

IF OBJECT_ID('Security.fn_DocumentAccess') IS NULL
EXEC('CREATE FUNCTION Security.fn_DocumentAccess(@Department nvarchar(50))
RETURNS TABLE
WITH SCHEMABINDING
AS
RETURN
    SELECT 1 AS AccessGranted
    WHERE @Department IS NULL
       OR @Department = CAST(SESSION_CONTEXT(N''Department'') AS nvarchar(50))
       OR CAST(SESSION_CONTEXT(N''Role'') AS nvarchar(50)) = N''SupportAgent''');
GO

IF NOT EXISTS (SELECT 1 FROM sys.security_policies WHERE name = N'DocumentPolicy')
EXEC('CREATE SECURITY POLICY Security.DocumentPolicy
    ADD FILTER PREDICATE Security.fn_DocumentAccess(Department) ON dbo.Documents,
    ADD FILTER PREDICATE Security.fn_DocumentAccess(Department) ON dbo.DocumentChunks
    WITH (STATE = ON)');
GO

-- ===================== Phase 4: saved conversations =====================

IF OBJECT_ID('dbo.Conversations') IS NULL
CREATE TABLE dbo.Conversations
(
    Id        uniqueidentifier NOT NULL CONSTRAINT PK_Conversations PRIMARY KEY,
    Owner     nvarchar(50)     NOT NULL,
    Title     nvarchar(200)    NOT NULL,
    CreatedAt datetime2(0)     NOT NULL CONSTRAINT DF_Conversations_CreatedAt DEFAULT sysutcdatetime(),
    UpdatedAt datetime2(0)     NOT NULL CONSTRAINT DF_Conversations_UpdatedAt DEFAULT sysutcdatetime(),
    INDEX IX_Conversations_Owner_UpdatedAt (Owner, UpdatedAt DESC)
);
GO

-- Each message is stored as JSON in Microsoft.Extensions.AI's own format, so tool calls and
-- tool results survive a restart exactly as the model produced them.
IF OBJECT_ID('dbo.ConversationMessages') IS NULL
CREATE TABLE dbo.ConversationMessages
(
    ConversationId uniqueidentifier NOT NULL CONSTRAINT FK_ConversationMessages_Conversations
                   REFERENCES dbo.Conversations(Id) ON DELETE CASCADE,
    Sequence       int           NOT NULL,
    Owner          nvarchar(50)  NOT NULL,
    Role           nvarchar(20)  NOT NULL,
    MessageJson    nvarchar(max) NOT NULL,
    CONSTRAINT PK_ConversationMessages PRIMARY KEY (ConversationId, Sequence)
);
GO

-- Conversations are private: only the user who owns them can read or write them.
-- Not even IT support agents can read other people's chats.
IF OBJECT_ID('Security.fn_OwnerAccess') IS NULL
EXEC('CREATE FUNCTION Security.fn_OwnerAccess(@Owner nvarchar(50))
RETURNS TABLE
WITH SCHEMABINDING
AS
RETURN
    SELECT 1 AS AccessGranted
    WHERE @Owner = CAST(SESSION_CONTEXT(N''UserName'') AS nvarchar(50))');
GO

IF NOT EXISTS (SELECT 1 FROM sys.security_policies WHERE name = N'ConversationPolicy')
EXEC('CREATE SECURITY POLICY Security.ConversationPolicy
    ADD FILTER PREDICATE Security.fn_OwnerAccess(Owner) ON dbo.Conversations,
    ADD BLOCK PREDICATE Security.fn_OwnerAccess(Owner) ON dbo.Conversations AFTER INSERT,
    ADD BLOCK PREDICATE Security.fn_OwnerAccess(Owner) ON dbo.Conversations AFTER UPDATE,
    ADD FILTER PREDICATE Security.fn_OwnerAccess(Owner) ON dbo.ConversationMessages,
    ADD BLOCK PREDICATE Security.fn_OwnerAccess(Owner) ON dbo.ConversationMessages AFTER INSERT
    WITH (STATE = ON)');
GO
