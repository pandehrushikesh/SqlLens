-- Development schema: the tiny invented 5-table imaging schema from the P0 spike.
-- Replaced by the ~30-table P1 test database later. All names and data are fake.

CREATE TABLE dbo.PT_MSTR (            -- patient master
    PT_ID     int          NOT NULL PRIMARY KEY,
    MRN       varchar(20)  NOT NULL,  -- medical record number (sensitive)
    PT_FNAME  nvarchar(50) NOT NULL,  -- first name (sensitive)
    PT_LNAME  nvarchar(50) NOT NULL,  -- last name (sensitive)
    PT_DOB    date         NOT NULL,  -- date of birth (sensitive)
    PT_SEX    char(1)      NOT NULL,  -- 'M','F','U'
    CRT_DT    datetime     NOT NULL   -- row created
);

CREATE TABLE dbo.MOD_LKP (            -- modality lookup
    MOD_CD    varchar(4)   NOT NULL PRIMARY KEY,  -- 'CT','MR','US','XR','NM'
    MOD_DESC  nvarchar(50) NOT NULL
);

CREATE TABLE dbo.REF_PHYS (           -- physicians (referring doctors and radiologists)
    PHYS_ID   int           NOT NULL PRIMARY KEY,
    PHYS_NM   nvarchar(100) NOT NULL,
    DEPT_CD   varchar(10)   NOT NULL, -- 'RAD' = radiology, others are referring departments
    ACTV_FLG  bit           NOT NULL  -- 1 = active
);

CREATE TABLE dbo.STDY_HDR (           -- imaging study header
    STDY_ID      int          NOT NULL PRIMARY KEY,
    PT_ID        int          NOT NULL REFERENCES dbo.PT_MSTR(PT_ID),
    MOD_CD       varchar(4)   NOT NULL REFERENCES dbo.MOD_LKP(MOD_CD),
    REF_PHYS_ID  int          NOT NULL REFERENCES dbo.REF_PHYS(PHYS_ID), -- ordering doctor
    ACC_NO       varchar(16)  NOT NULL,  -- accession number
    STDY_DT      datetime     NOT NULL,  -- study date/time
    STDY_STAT    char(1)      NOT NULL,  -- 'S' scheduled, 'C' completed, 'X' cancelled
    BODY_PART    nvarchar(30) NULL
);

CREATE TABLE dbo.RPT_DTL (            -- radiology report
    RPT_ID    int      NOT NULL PRIMARY KEY,
    STDY_ID   int      NOT NULL REFERENCES dbo.STDY_HDR(STDY_ID),
    RAD_ID    int      NOT NULL REFERENCES dbo.REF_PHYS(PHYS_ID), -- reporting radiologist
    RPT_STAT  char(1)  NOT NULL,  -- 'P' preliminary, 'F' final
    SIGN_DT   datetime NULL,      -- when signed
    TAT_MIN   int      NULL       -- turnaround in minutes, study to signature
);
