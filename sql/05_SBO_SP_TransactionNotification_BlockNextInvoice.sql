-- ============================================================================
-- COMPANY-WIDE BLOCK: PREVENT NEW A/R INVOICE IF ANY ACTIVE GOODS INVOICE (>= 2026-12-01)
-- IS MISSING E-WAY BILL (U_ewayBNo) - NO BYPASS (JAY EXTRUTECH / JEGIS)
-- Paste inside SBO_SP_TransactionNotification (-- ADD YOUR CODE HERE)
-- ============================================================================
IF :object_type = '13' AND :transaction_type = 'A' THEN
    BEGIN
        DECLARE v_curr_de INT := CAST(:list_of_cols_val_tab_del AS INTEGER);
        DECLARE v_canceled NVARCHAR(5) := 'N';
        DECLARE v_pend_cnt INT := 0;
        DECLARE v_pend_doc NVARCHAR(50) := '';
        DECLARE v_pend_dt NVARCHAR(20) := '';

        SELECT IFNULL(MAX("CANCELED"), 'N')
        INTO v_canceled
        FROM "OINV"
        WHERE "DocEntry" = :v_curr_de;

        -- Only check for regular new A/R Invoices (allow Cancellation docs CANCELED = 'C')
        IF :v_canceled = 'N' THEN
            SELECT COUNT(*)
            INTO v_pend_cnt
            FROM "OINV" T0
            WHERE T0."DocEntry" <> :v_curr_de
              AND T0."CANCELED" = 'N'
              AND T0."DocType" = 'I'
              AND T0."DocDate" >= TO_DATE('2026-12-01', 'YYYY-MM-DD')
              AND (IFNULL(TRIM(T0."U_ewayBNo"), '') = '' OR UPPER(T0."U_ewayBNo") LIKE '%CANCEL%');

            IF :v_pend_cnt > 0 THEN
                SELECT TOP 1
                    IFNULL(N."SeriesName", '') || '/' || CAST(T0."DocNum" AS VARCHAR(20)),
                    TO_VARCHAR(T0."DocDate", 'DD-MM-YYYY')
                INTO v_pend_doc, v_pend_dt
                FROM "OINV" T0
                LEFT JOIN "NNM1" N ON T0."Series" = N."Series"
                WHERE T0."DocEntry" <> :v_curr_de
                  AND T0."CANCELED" = 'N'
                  AND T0."DocType" = 'I'
                  AND T0."DocDate" >= TO_DATE('2026-12-01', 'YYYY-MM-DD')
                  AND (IFNULL(TRIM(T0."U_ewayBNo"), '') = '' OR UPPER(T0."U_ewayBNo") LIKE '%CANCEL%')
                ORDER BY T0."DocEntry" DESC;

                error := -5002;
                error_message := 'Cannot create new A/R Invoice: Invoice ' || :v_pend_doc || ' (Date: ' || :v_pend_dt || ') is missing active E-Way Bill (U_ewayBNo). Please generate E-Way Bill or cancel that invoice first.';
            END IF;
        END IF;
    END;
END IF;
