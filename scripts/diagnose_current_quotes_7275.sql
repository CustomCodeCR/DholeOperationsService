-- Read-only reconciliation; execute against the authorized staging Operations DB.
BEGIN TRANSACTION READ ONLY;
SELECT status, count(*) AS records, count(DISTINCT case_id) AS cases
FROM operations.operations_case_quote_links GROUP BY status ORDER BY status;
WITH links AS (
 SELECT case_id, count(*) FILTER (WHERE status = 'LINKED') AS old_count,
 count(*) FILTER (WHERE status IN ('ACCEPTED','LINKED')) AS current_count,
 count(*) FILTER (WHERE status IN ('ACCEPTED','LINKED') AND (quote_number IS NULL OR btrim(quote_number) = '')) AS missing_number
 FROM operations.operations_case_quote_links GROUP BY case_id
)
SELECT count(*) FILTER (WHERE coalesce(old_count,0)=0 AND coalesce(current_count,0)>0) AS false_without_quo_7274,
 count(*) FILTER (WHERE current_count>1) AS multiple_current_links,
 count(*) FILTER (WHERE c.source_quote_id IS NOT NULL AND coalesce(current_count,0)=0) AS source_pointer_without_current_link,
 coalesce(sum(missing_number),0) AS current_links_missing_number
FROM operations.operations_cases c LEFT JOIN links l ON l.case_id=c.id;
SELECT count(*) AS duplicate_current_identity_groups FROM (
 SELECT case_id, quote_id, quote_option_id FROM operations.operations_case_quote_links
 WHERE status IN ('ACCEPTED','LINKED') GROUP BY case_id, quote_id, quote_option_id HAVING count(*)>1
) duplicates;
ROLLBACK;
