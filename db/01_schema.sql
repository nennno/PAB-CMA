-- Create database if it does not exist
IF DB_ID(N'PAB_CMA') IS NULL
BEGIN
    PRINT 'Creating database [PAB_CMA]';
    CREATE DATABASE [PAB_CMA];
END
GO

USE [PAB_CMA];
GO

-- Create ClickHeader table if it does not exist
IF OBJECT_ID(N'dbo.ClickHeader', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClickHeader(
        ID_MSG nvarchar(100) NOT NULL PRIMARY KEY,
        SENDER nvarchar(100) NULL,
        TARGET nvarchar(100) NULL,
        DT_RICHIESTA datetime NULL
    );
END
GO

-- Create ClickMaterial table if it does not exist
IF OBJECT_ID(N'dbo.ClickMaterial', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClickMaterial(
        ID_MSG nvarchar(100) NOT NULL,
        TD nvarchar(100) NOT NULL,
        DISEGNO nvarchar(100) NULL,
        PDU nvarchar(100) NULL,
        GDD nvarchar(100) NULL,
        DT_EVASIONE datetime NULL,
        MDR nvarchar(100) NULL,
        QTA int NULL,
        AREA_COMP nvarchar(100) NULL,
        QTA_RECEIVED int NULL,
        RECEIPT_DATE datetime NULL,
        MESSAGE_TYPE nvarchar(100) NULL,
        STATUS nvarchar(50) NULL,
        CONSTRAINT PK_ClickMaterial PRIMARY KEY (ID_MSG, TD),
        CONSTRAINT FK_ClickMaterial_ClickHeader FOREIGN KEY (ID_MSG) REFERENCES dbo.ClickHeader(ID_MSG)
    );
END
ELSE
BEGIN
    -- Ensure STATUS column exists for upgrades
    IF NOT EXISTS (
        SELECT 1 FROM sys.columns c
        WHERE c.object_id = OBJECT_ID(N'dbo.ClickMaterial') AND c.name = N'STATUS'
    )
    BEGIN
        ALTER TABLE dbo.ClickMaterial ADD STATUS nvarchar(50) NULL;
    END
END
GO

-- Create PrinterConfig table if it does not exist
IF OBJECT_ID(N'dbo.PrinterConfig', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PrinterConfig(
        TARGET nvarchar(100) NOT NULL PRIMARY KEY,
        CompanyName nvarchar(200) NULL,
        PrinterIp nvarchar(200) NOT NULL,
        Port int NOT NULL DEFAULT(9100),
        Copies int NOT NULL DEFAULT(1),
        Enabled bit NOT NULL DEFAULT(1)
    );
END
ELSE
BEGIN
    -- Add CompanyName if missing
    IF NOT EXISTS (
        SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.PrinterConfig') AND c.name = N'CompanyName'
    )
    BEGIN
        ALTER TABLE dbo.PrinterConfig ADD CompanyName nvarchar(200) NULL;
    END
END
GO

-- AppSettings to store application-wide settings like WatchFolder
IF OBJECT_ID(N'dbo.AppSettings', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AppSettings(
        [Key] nvarchar(100) NOT NULL PRIMARY KEY,
        [Value] nvarchar(max) NULL
    );
END
GO

-- AdminAuth to store hashed admin password and salt
IF OBJECT_ID(N'dbo.AdminAuth', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AdminAuth(
        Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
        Salt varbinary(32) NOT NULL,
        Hash varbinary(64) NOT NULL,
        UpdatedAt datetime NOT NULL DEFAULT(GETDATE())
    );
END
GO

-- PrinterPnException: override printer by Part Number (DISEGNO)
IF OBJECT_ID(N'dbo.PrinterPnException', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.PrinterPnException(
        PartNumber nvarchar(200) NOT NULL PRIMARY KEY,
        TARGET nvarchar(100) NOT NULL,
        Copies int NOT NULL DEFAULT(1),
        Enabled bit NOT NULL DEFAULT(1)
    );
END
GO

-- Migration: if PrinterPnException still has PrinterIp column, recreate with TARGET
IF EXISTS (
    SELECT 1 FROM sys.columns c
    WHERE c.object_id = OBJECT_ID(N'dbo.PrinterPnException') AND c.name = N'PrinterIp'
)
BEGIN
    DROP TABLE dbo.PrinterPnException;
    CREATE TABLE dbo.PrinterPnException(
        PartNumber nvarchar(200) NOT NULL PRIMARY KEY,
        TARGET nvarchar(100) NOT NULL,
        Copies int NOT NULL DEFAULT(1),
        Enabled bit NOT NULL DEFAULT(1)
    );
END
GO
