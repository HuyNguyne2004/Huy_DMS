local ok, meta = pcall(cjson.decode, redis.call('GET', KEYS[1]) or '')
if not ok or meta.schemaVersion ~= 1 or meta.state ~= 'ready' or meta.generation ~= ARGV[1]
    or meta.serverRunId ~= ARGV[2] then return 'stale' end
if #ARGV[3] > 2097152 then return 'invalid' end
local valid, entries = pcall(cjson.decode, ARGV[3])
if not valid or type(entries) ~= 'table' or #entries > 32 then return 'invalid' end
for _, entry in ipairs(entries) do
    if type(entry.key) ~= 'string' or string.sub(entry.key,1,4) ~= 'dms:' then return 'invalid' end
    if redis.call('GET', entry.key) ~= entry.value then return 'mismatch' end
end
return 'verified'
