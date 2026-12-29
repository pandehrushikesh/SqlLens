-- Exposure layer and reader role for SqlLens.
--
-- Design: the model and the reader only ever see the 'lens' schema. It holds one view per table,
-- with the same name, exposing only columns not marked sensitive. Tables marked sensitive as a
-- whole get no view at all. The dbo schema itself is denied to the reader.
--
-- Why views and not only column DENYs: with a column DENY, SQL Server also refuses a bare
-- COUNT(*) on that table (seen in the first P1 run). Views make COUNT(*) and SELECT * safe, and
-- they turn the exposure allowlist into structure: what is not in 'lens' does not exist for SqlLens.
-- The views are owned by dbo, so ownership chaining lets them read dbo tables without table grants.
--
-- The reader is a database user WITHOUT LOGIN (test with EXECUTE AS USER = 'sqllens_app').
-- P3 can map a real SQL login to the role later.

CREATE SCHEMA lens AUTHORIZATION dbo;
GO

-- One view per table that is not wholly sensitive, with only its non-sensitive columns.
DECLARE @tbl sysname, @cols nvarchar(max), @view nvarchar(max);
DECLARE tables_cur CURSOR LOCAL FAST_FORWARD FOR
    SELECT t.name,
           STRING_AGG(CAST(QUOTENAME(c.name) AS nvarchar(max)), N', ') WITHIN GROUP (ORDER BY c.column_id)
    FROM sys.tables t
    JOIN sys.columns c ON c.object_id = t.object_id
    WHERE t.schema_id = SCHEMA_ID('dbo')
      AND NOT EXISTS (SELECT 1 FROM dbo.vw_SqlLensSensitivity s WHERE s.TableName = t.name AND s.ColumnName IS NULL)
      AND NOT EXISTS (SELECT 1 FROM dbo.vw_SqlLensSensitivity s WHERE s.TableName = t.name AND s.ColumnName = c.name)
    GROUP BY t.name;
OPEN tables_cur;
FETCH NEXT FROM tables_cur INTO @tbl, @cols;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @view = N'CREATE VIEW lens.' + QUOTENAME(@tbl) + N' AS SELECT ' + @cols + N' FROM dbo.' + QUOTENAME(@tbl) + N';';
    EXEC sys.sp_executesql @view;
    FETCH NEXT FROM tables_cur INTO @tbl, @cols;
END
CLOSE tables_cur;
DEALLOCATE tables_cur;
GO

CREATE ROLE sqllens_reader;
CREATE USER sqllens_app WITHOUT LOGIN;
ALTER ROLE sqllens_reader ADD MEMBER sqllens_app;

GRANT SELECT ON SCHEMA::lens TO sqllens_reader;
DENY SELECT, INSERT, UPDATE, DELETE, EXECUTE, ALTER, REFERENCES ON SCHEMA::dbo TO sqllens_reader;
DENY INSERT, UPDATE, DELETE, EXECUTE, ALTER, REFERENCES ON SCHEMA::lens TO sqllens_reader;
DENY CREATE TABLE, CREATE VIEW, CREATE PROCEDURE, CREATE FUNCTION TO sqllens_reader;
GO

-- Belt and braces: also deny the sensitive objects directly, in case dbo is ever granted by mistake.
DECLARE @sql nvarchar(max) = N'';
SELECT @sql += CASE WHEN ColumnName IS NULL
                    THEN N'DENY SELECT ON dbo.' + QUOTENAME(TableName) + N' TO sqllens_reader;' + NCHAR(10)
                    ELSE N'DENY SELECT ON dbo.' + QUOTENAME(TableName) + N' (' + QUOTENAME(ColumnName) + N') TO sqllens_reader;' + NCHAR(10)
               END
FROM dbo.vw_SqlLensSensitivity;
EXEC sys.sp_executesql @sql;
GO
