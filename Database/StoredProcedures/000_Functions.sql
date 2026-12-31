-- Same rules as VSOL.SNMP.Core.Onu.SerialNormalizer (text form). Keep both in step.
-- "vsol-1234abcd" -> "VSOL1234ABCD"; "56534F4C1234ABCD" (hex vendor) -> "VSOL1234ABCD".
CREATE OR ALTER FUNCTION dbo.fn_SnmpNormalizeSerial (@Serial nvarchar(100))
RETURNS varchar(32)
WITH SCHEMABINDING
AS
BEGIN
    DECLARE @s varchar(100) = UPPER(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(@Serial)),
        ' ', ''), ':', ''), '-', ''), '.', ''), CHAR(9), ''));
    IF @s IS NULL OR @s = '' RETURN NULL;

    IF LEN(@s) = 16 AND @s NOT LIKE '%[^0123456789ABCDEF]%'
    BEGIN
        DECLARE @vendor varbinary(4) = CONVERT(varbinary(4), LEFT(@s, 8), 2);
        IF  SUBSTRING(@vendor, 1, 1) BETWEEN 0x41 AND 0x5A
        AND SUBSTRING(@vendor, 2, 1) BETWEEN 0x41 AND 0x5A
        AND SUBSTRING(@vendor, 3, 1) BETWEEN 0x41 AND 0x5A
        AND SUBSTRING(@vendor, 4, 1) BETWEEN 0x41 AND 0x5A
            RETURN CAST(@vendor AS varchar(4)) + SUBSTRING(@s, 9, 8);
    END
    RETURN LEFT(@s, 32);
END;
GO
