-- Explicit, single-entry quarantine replay. Default dry-run; never delete quarantine evidence.
-- redis-cli --eval scripts/replay_pricing_acceptance_quarantine.lua SOURCE QUARANTINE REPLAY_MARKERS , ENTRY_ID dry-run
-- Use apply only after remediation, approval and durable Redis persistence verification.
local mode = ARGV[2] or 'dry-run'
if mode ~= 'dry-run' and mode ~= 'apply' then return redis.error_reply('Invalid mode') end
local rows = redis.call('XRANGE', KEYS[2], ARGV[1], ARGV[1], 'COUNT', 1)
if #rows ~= 1 then return redis.error_reply('Quarantine entry not found') end
local fields = rows[1][2]
local metadata = {}
for i=1,#fields,2 do metadata[fields[i]] = fields[i+1] end
if metadata.source_stream ~= KEYS[1] then return redis.error_reply('Wrong source stream') end
if metadata.reason == 'INVALID_SOURCE' or metadata.reason == 'INVALID_EVENT_ID' then
    return redis.error_reply('Untrusted event: verified Pricing must republish')
end
local original = cjson.decode(metadata.original_fields_json)
if #original == 0 or #original % 2 ~= 0 then return redis.error_reply('Invalid original field pairs') end
local source = {}
for i=1,#original,2 do source[original[i]] = original[i+1] end
local eventId = source['header:event_id'] or source['header:message_id'] or source.id
if source['header:source_service'] ~= 'DholePricingService' or not eventId or eventId == '' then
    return redis.error_reply('Missing trusted source or durable event ID')
end
local existing = redis.call('HGET', KEYS[3], ARGV[1])
if existing then return {'ALREADY_REPLAYED', existing} end
if mode == 'dry-run' then return {'WOULD_REPLAY', eventId, metadata.reason} end
local newId = redis.call('XADD', KEYS[1], '*', unpack(original))
redis.call('HSET', KEYS[3], ARGV[1], newId)
return {'REPLAYED', newId}
