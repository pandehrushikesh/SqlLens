-- Reader role for SqlLens: SELECT only, and DENY on everything marked sensitive.
-- Uses a database user WITHOUT LOGIN, so no server-level sign-in mode change is needed.
-- Test it with: EXECUTE AS USER = 'sqllens_app'; SELECT ...; REVERT;
-- P3 can later map a real login to this role.

CREATE ROLE sqllens_reader;
CREATE USER sqllens_app WITHOUT LOGIN;
ALTER ROLE sqllens_reader ADD MEMBER sqllens_app;

GRANT SELECT ON SCHEMA::dbo TO sqllens_reader;
DENY INSERT, UPDATE, DELETE, EXECUTE, ALTER, REFERENCES ON SCHEMA::dbo TO sqllens_reader;
DENY CREATE TABLE, CREATE VIEW, CREATE PROCEDURE, CREATE FUNCTION TO sqllens_reader;

-- The marker view itself is metadata for SqlLens, not for the model's queries.
DENY SELECT ON dbo.vw_SqlLensSensitivity TO sqllens_reader;
GO

DECLARE @sql nvarchar(max) = N'';
SELECT @sql += CASE WHEN ColumnName IS NULL
                    THEN N'DENY SELECT ON dbo.' + QUOTENAME(TableName) + N' TO sqllens_reader;' + CHAR(10)
                    ELSE N'DENY SELECT ON dbo.' + QUOTENAME(TableName) + N' (' + QUOTENAME(ColumnName) + N') TO sqllens_reader;' + CHAR(10)
               END
FROM dbo.vw_SqlLensSensitivity;
EXEC sys.sp_executesql @sql;
GO
