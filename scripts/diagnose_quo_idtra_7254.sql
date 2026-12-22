-- Execute with an authorized read-only role against Operations. No data mutations.
BEGIN TRANSACTION READ ONLY;
SET LOCAL statement_timeout = '15s';
WITH requested AS (
    SELECT DISTINCT id FROM operations.operations_cases
    WHERE sequence_number IN (13044, 13114, 13112)
    UNION
    SELECT case_id FROM operations.operations_case_quote_links WHERE quote_number = 'QUO-00000-001011'
), related_options AS (
    SELECT DISTINCT quote_option_id FROM operations.operations_case_quote_links
    WHERE case_id IN (SELECT id FROM requested) AND quote_option_id IS NOT NULL
)
SELECT c.idtra, c.id AS case_id, c.company_id, c.account_id, c.status AS case_status,
       c.source_quote_id, c.source_quote_option_id, l.quote_number, l.quote_id,
       l.quote_option_id, l.status AS link_status, l.is_primary, l.linked_at_utc
FROM operations.operations_cases c
LEFT JOIN operations.operations_case_quote_links l ON l.case_id = c.id
WHERE c.id IN (SELECT id FROM requested)
   OR c.source_quote_option_id IN (SELECT quote_option_id FROM related_options)
   OR l.quote_option_id IN (SELECT quote_option_id FROM related_options)
ORDER BY c.idtra, l.linked_at_utc;
ROLLBACK;
