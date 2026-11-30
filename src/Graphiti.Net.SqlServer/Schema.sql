-- The schema of the SQL Server driver (plan 0008), for SQL Server 2025 and Azure SQL Database.
--
-- The script is one batch with no GO, so that a client can send it as one command.
-- It creates only the objects that are missing. A second run changes nothing.
-- The caller sets one value: $(EMBEDDING_DIM), the count of dimensions of an embedding (1 to 1998).
-- The driver replaces the text $(EMBEDDING_DIM) before it sends the script. sqlcmd does the same:
--   sqlcmd -I -d <database> -v EMBEDDING_DIM=1024 -i Schema.sql
--
-- The script takes an application lock for the session, not for a transaction, because
-- CREATE FULLTEXT CATALOG and CREATE FULLTEXT INDEX cannot run inside a user transaction.

SET NOCOUNT ON;
-- The persisted hash column needs this setting, for the creation and for each later write.
-- Microsoft.Data.SqlClient has it on by default. sqlcmd has it off unless the option -I is given.
SET QUOTED_IDENTIFIER ON;

DECLARE @lock int;
EXEC @lock = sp_getapplock
    @Resource = N'graphiti_schema', @LockMode = N'Exclusive', @LockOwner = N'Session', @LockTimeout = 60000;
IF @lock < 0
    THROW 50001, N'Graphiti: the schema lock was not granted in 60 seconds.', 1;

BEGIN TRY
    IF SCHEMA_ID(N'graphiti') IS NULL
        EXEC (N'CREATE SCHEMA graphiti');

    -- One row. It holds the values that the column types depend on.
    IF OBJECT_ID(N'graphiti.schema_info', N'U') IS NULL
    BEGIN
        CREATE TABLE graphiti.schema_info (
            id             int               NOT NULL CONSTRAINT pk_schema_info PRIMARY KEY
                                                      CONSTRAINT ck_schema_info_one_row CHECK (id = 1),
            schema_version int               NOT NULL,
            embedding_dim  int               NOT NULL,
            created_at     datetimeoffset(7) NOT NULL CONSTRAINT df_schema_info_created_at DEFAULT SYSDATETIMEOFFSET()
        );
        INSERT graphiti.schema_info (id, schema_version, embedding_dim) VALUES (1, 1, $(EMBEDDING_DIM));
    END;

    IF (SELECT embedding_dim FROM graphiti.schema_info WHERE id = 1) <> $(EMBEDDING_DIM)
        THROW 50002, N'Graphiti: the schema of this database has another embedding dimension than $(EMBEDDING_DIM).', 1;

    -- Text columns have a binary collation, so that a comparison is exact, as in Neo4j.
    -- A list or a dictionary is JSON text. The text type keeps each number as the client wrote it.
    -- Each table has its rows in the order of (group_id, uuid), because each search reads one group.

    -- Entity node. Neo4j: label Entity.
    IF OBJECT_ID(N'graphiti.entity_node', N'U') IS NULL
        CREATE TABLE graphiti.entity_node (
            uuid           nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL,
            group_id       nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
            name           nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
            summary        nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
            labels         nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL
                           CONSTRAINT ck_entity_node_labels CHECK (ISJSON(labels) = 1),
            attributes     nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL
                           CONSTRAINT ck_entity_node_attributes CHECK (ISJSON(attributes) = 1),
            name_embedding vector($(EMBEDDING_DIM)) NULL,
            created_at     datetimeoffset(7) NOT NULL,
            -- An index key cannot hold nvarchar(max), so the lookup by exact name uses this hash.
            name_hash      AS CAST(HASHBYTES('SHA2_256', name) AS binary(32)) PERSISTED,
            CONSTRAINT pk_entity_node PRIMARY KEY NONCLUSTERED (uuid)
        );
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.entity_node') AND name = N'cx_entity_node_group')
        CREATE UNIQUE CLUSTERED INDEX cx_entity_node_group ON graphiti.entity_node (group_id, uuid);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.entity_node') AND name = N'ix_entity_node_name')
        CREATE INDEX ix_entity_node_name ON graphiti.entity_node (group_id, name_hash);

    -- Episodic node. Neo4j: label Episodic.
    IF OBJECT_ID(N'graphiti.episodic_node', N'U') IS NULL
        CREATE TABLE graphiti.episodic_node (
            uuid               nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL,
            group_id           nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
            name               nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
            source             nvarchar(64)  COLLATE Latin1_General_100_BIN2 NOT NULL,
            source_description nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
            content            nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
            entity_edges       nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL
                               CONSTRAINT ck_episodic_node_entity_edges CHECK (ISJSON(entity_edges) = 1),
            created_at         datetimeoffset(7) NOT NULL,
            valid_at           datetimeoffset(7) NOT NULL,
            CONSTRAINT pk_episodic_node PRIMARY KEY NONCLUSTERED (uuid)
        );
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.episodic_node') AND name = N'cx_episodic_node_group')
        CREATE UNIQUE CLUSTERED INDEX cx_episodic_node_group ON graphiti.episodic_node (group_id, uuid);
    -- The read of the last episodes before a reference time.
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.episodic_node') AND name = N'ix_episodic_node_valid_at')
        CREATE INDEX ix_episodic_node_valid_at ON graphiti.episodic_node (group_id, valid_at);

    -- Entity edge. Neo4j: relationship type RELATES_TO, from Entity to Entity.
    -- A foreign key cannot cascade on two paths to one table, so the driver deletes the edges of a node first.
    IF OBJECT_ID(N'graphiti.entity_edge', N'U') IS NULL
        CREATE TABLE graphiti.entity_edge (
            uuid             nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL,
            group_id         nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
            source_node_uuid nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL
                             CONSTRAINT fk_entity_edge_source REFERENCES graphiti.entity_node (uuid),
            target_node_uuid nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL
                             CONSTRAINT fk_entity_edge_target REFERENCES graphiti.entity_node (uuid),
            name             nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
            fact             nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
            fact_embedding   vector($(EMBEDDING_DIM)) NULL,
            episodes         nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL
                             CONSTRAINT ck_entity_edge_episodes CHECK (ISJSON(episodes) = 1),
            attributes       nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL
                             CONSTRAINT ck_entity_edge_attributes CHECK (ISJSON(attributes) = 1),
            created_at       datetimeoffset(7) NOT NULL,
            expired_at       datetimeoffset(7) NULL,
            valid_at         datetimeoffset(7) NULL,
            invalid_at       datetimeoffset(7) NULL,
            reference_time   datetimeoffset(7) NULL,
            CONSTRAINT pk_entity_edge PRIMARY KEY NONCLUSTERED (uuid)
        );
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.entity_edge') AND name = N'cx_entity_edge_group')
        CREATE UNIQUE CLUSTERED INDEX cx_entity_edge_group ON graphiti.entity_edge (group_id, uuid);
    -- The two directions of a step of the breadth-first search.
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.entity_edge') AND name = N'ix_entity_edge_source')
        CREATE INDEX ix_entity_edge_source ON graphiti.entity_edge (source_node_uuid) INCLUDE (target_node_uuid);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.entity_edge') AND name = N'ix_entity_edge_target')
        CREATE INDEX ix_entity_edge_target ON graphiti.entity_edge (target_node_uuid) INCLUDE (source_node_uuid);

    -- Community node. Neo4j: label Community.
    IF OBJECT_ID(N'graphiti.community_node', N'U') IS NULL
        CREATE TABLE graphiti.community_node (
            uuid           nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL,
            group_id       nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
            name           nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
            summary        nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
            name_embedding vector($(EMBEDDING_DIM)) NULL,
            created_at     datetimeoffset(7) NOT NULL,
            CONSTRAINT pk_community_node PRIMARY KEY NONCLUSTERED (uuid)
        );
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.community_node') AND name = N'cx_community_node_group')
        CREATE UNIQUE CLUSTERED INDEX cx_community_node_group ON graphiti.community_node (group_id, uuid);

    -- Saga node. Neo4j: label Saga.
    IF OBJECT_ID(N'graphiti.saga_node', N'U') IS NULL
        CREATE TABLE graphiti.saga_node (
            uuid                             nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL,
            group_id                         nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
            name                             nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
            summary                          nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL,
            first_episode_uuid               nvarchar(255) COLLATE Latin1_General_100_BIN2 NULL,
            last_episode_uuid                nvarchar(255) COLLATE Latin1_General_100_BIN2 NULL,
            last_summarized_at               datetimeoffset(7) NULL,
            last_summarized_episode_valid_at datetimeoffset(7) NULL,
            created_at                       datetimeoffset(7) NOT NULL,
            name_hash                        AS CAST(HASHBYTES('SHA2_256', name) AS binary(32)) PERSISTED,
            CONSTRAINT pk_saga_node PRIMARY KEY NONCLUSTERED (uuid)
        );
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.saga_node') AND name = N'cx_saga_node_group')
        CREATE UNIQUE CLUSTERED INDEX cx_saga_node_group ON graphiti.saga_node (group_id, uuid);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.saga_node') AND name = N'ix_saga_node_name')
        CREATE INDEX ix_saga_node_name ON graphiti.saga_node (group_id, name_hash);
    -- Episodic edge. Neo4j: relationship type MENTIONS, from Episodic to Entity.
    IF OBJECT_ID(N'graphiti.episodic_edge', N'U') IS NULL
        CREATE TABLE graphiti.episodic_edge (
            uuid             nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL,
            group_id         nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
            source_node_uuid nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL
                             CONSTRAINT fk_episodic_edge_source REFERENCES graphiti.episodic_node (uuid),
            target_node_uuid nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL
                             CONSTRAINT fk_episodic_edge_target REFERENCES graphiti.entity_node (uuid),
            created_at       datetimeoffset(7) NOT NULL,
            CONSTRAINT pk_episodic_edge PRIMARY KEY NONCLUSTERED (uuid)
        );
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.episodic_edge') AND name = N'cx_episodic_edge_group')
        CREATE UNIQUE CLUSTERED INDEX cx_episodic_edge_group ON graphiti.episodic_edge (group_id, uuid);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.episodic_edge') AND name = N'ix_episodic_edge_source')
        CREATE INDEX ix_episodic_edge_source ON graphiti.episodic_edge (source_node_uuid) INCLUDE (target_node_uuid);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.episodic_edge') AND name = N'ix_episodic_edge_target')
        CREATE INDEX ix_episodic_edge_target ON graphiti.episodic_edge (target_node_uuid) INCLUDE (source_node_uuid);

    -- Community edge. Neo4j: relationship type HAS_MEMBER, from Community to Entity or Community.
    -- The target is a node of one of two tables, so it has no foreign key.
    IF OBJECT_ID(N'graphiti.community_edge', N'U') IS NULL
        CREATE TABLE graphiti.community_edge (
            uuid             nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL,
            group_id         nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
            source_node_uuid nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL
                             CONSTRAINT fk_community_edge_source REFERENCES graphiti.community_node (uuid),
            target_node_uuid nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL,
            created_at       datetimeoffset(7) NOT NULL,
            CONSTRAINT pk_community_edge PRIMARY KEY NONCLUSTERED (uuid)
        );
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.community_edge') AND name = N'cx_community_edge_group')
        CREATE UNIQUE CLUSTERED INDEX cx_community_edge_group ON graphiti.community_edge (group_id, uuid);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.community_edge') AND name = N'ix_community_edge_source')
        CREATE INDEX ix_community_edge_source ON graphiti.community_edge (source_node_uuid) INCLUDE (target_node_uuid);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.community_edge') AND name = N'ix_community_edge_target')
        CREATE INDEX ix_community_edge_target ON graphiti.community_edge (target_node_uuid) INCLUDE (source_node_uuid);

    -- Has-episode edge. Neo4j: relationship type HAS_EPISODE, from Saga to Episodic.
    IF OBJECT_ID(N'graphiti.has_episode_edge', N'U') IS NULL
        CREATE TABLE graphiti.has_episode_edge (
            uuid             nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL,
            group_id         nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
            source_node_uuid nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL
                             CONSTRAINT fk_has_episode_edge_source REFERENCES graphiti.saga_node (uuid),
            target_node_uuid nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL
                             CONSTRAINT fk_has_episode_edge_target REFERENCES graphiti.episodic_node (uuid),
            created_at       datetimeoffset(7) NOT NULL,
            CONSTRAINT pk_has_episode_edge PRIMARY KEY NONCLUSTERED (uuid)
        );
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.has_episode_edge') AND name = N'cx_has_episode_edge_group')
        CREATE UNIQUE CLUSTERED INDEX cx_has_episode_edge_group ON graphiti.has_episode_edge (group_id, uuid);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.has_episode_edge') AND name = N'ix_has_episode_edge_source')
        CREATE INDEX ix_has_episode_edge_source ON graphiti.has_episode_edge (source_node_uuid) INCLUDE (target_node_uuid);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.has_episode_edge') AND name = N'ix_has_episode_edge_target')
        CREATE INDEX ix_has_episode_edge_target ON graphiti.has_episode_edge (target_node_uuid) INCLUDE (source_node_uuid);

    -- Next-episode edge. Neo4j: relationship type NEXT_EPISODE, from Episodic to Episodic.
    IF OBJECT_ID(N'graphiti.next_episode_edge', N'U') IS NULL
        CREATE TABLE graphiti.next_episode_edge (
            uuid             nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL,
            group_id         nvarchar(128) COLLATE Latin1_General_100_BIN2 NOT NULL,
            source_node_uuid nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL
                             CONSTRAINT fk_next_episode_edge_source REFERENCES graphiti.episodic_node (uuid),
            target_node_uuid nvarchar(255) COLLATE Latin1_General_100_BIN2 NOT NULL
                             CONSTRAINT fk_next_episode_edge_target REFERENCES graphiti.episodic_node (uuid),
            created_at       datetimeoffset(7) NOT NULL,
            CONSTRAINT pk_next_episode_edge PRIMARY KEY NONCLUSTERED (uuid)
        );
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.next_episode_edge') AND name = N'cx_next_episode_edge_group')
        CREATE UNIQUE CLUSTERED INDEX cx_next_episode_edge_group ON graphiti.next_episode_edge (group_id, uuid);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.next_episode_edge') AND name = N'ix_next_episode_edge_source')
        CREATE INDEX ix_next_episode_edge_source ON graphiti.next_episode_edge (source_node_uuid) INCLUDE (target_node_uuid);
    IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'graphiti.next_episode_edge') AND name = N'ix_next_episode_edge_target')
        CREATE INDEX ix_next_episode_edge_target ON graphiti.next_episode_edge (target_node_uuid) INCLUDE (source_node_uuid);

    -- Full-text search. The columns are those of the Neo4j full-text indexes, without group_id,
    -- which is a WHERE clause here. The neutral language (0) has no word forms, and the stop list is off,
    -- as in the analyzer of the Neo4j indexes. An edge with no text has no full-text index.
    IF NOT EXISTS (SELECT 1 FROM sys.fulltext_catalogs WHERE name = N'graphiti_ft')
        CREATE FULLTEXT CATALOG graphiti_ft;
    IF NOT EXISTS (SELECT 1 FROM sys.fulltext_indexes WHERE object_id = OBJECT_ID(N'graphiti.entity_node'))
        CREATE FULLTEXT INDEX ON graphiti.entity_node (name LANGUAGE 0, summary LANGUAGE 0)
            KEY INDEX pk_entity_node ON graphiti_ft WITH (STOPLIST = OFF, CHANGE_TRACKING = AUTO);
    IF NOT EXISTS (SELECT 1 FROM sys.fulltext_indexes WHERE object_id = OBJECT_ID(N'graphiti.episodic_node'))
        CREATE FULLTEXT INDEX ON graphiti.episodic_node (content LANGUAGE 0, source LANGUAGE 0, source_description LANGUAGE 0)
            KEY INDEX pk_episodic_node ON graphiti_ft WITH (STOPLIST = OFF, CHANGE_TRACKING = AUTO);
    IF NOT EXISTS (SELECT 1 FROM sys.fulltext_indexes WHERE object_id = OBJECT_ID(N'graphiti.entity_edge'))
        CREATE FULLTEXT INDEX ON graphiti.entity_edge (name LANGUAGE 0, fact LANGUAGE 0)
            KEY INDEX pk_entity_edge ON graphiti_ft WITH (STOPLIST = OFF, CHANGE_TRACKING = AUTO);

    IF NOT EXISTS (SELECT 1 FROM sys.fulltext_indexes WHERE object_id = OBJECT_ID(N'graphiti.community_node'))
        CREATE FULLTEXT INDEX ON graphiti.community_node (name LANGUAGE 0)
            KEY INDEX pk_community_node ON graphiti_ft WITH (STOPLIST = OFF, CHANGE_TRACKING = AUTO);

    EXEC sp_releaseapplock @Resource = N'graphiti_schema', @LockOwner = N'Session';
END TRY
BEGIN CATCH
    EXEC sp_releaseapplock @Resource = N'graphiti_schema', @LockOwner = N'Session';
    THROW;
END CATCH;
