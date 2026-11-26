-- Recovery chỉ chạy khi meta đóng và đúng lease; snapshot raw JSON giữ typed arrays.
local raw = redis.call('GET', KEYS[1])
local ok, meta = pcall(cjson.decode, raw or '')
if not ok or meta.schemaVersion ~= 1 or meta.state ~= 'closed'
    or meta.generation ~= ARGV[1] or meta.serverRunId ~= ARGV[2] then return 'stale' end
if ARGV[3] == 'open' then
    if not ARGV[4] or ARGV[4] == '' or not ARGV[5] or ARGV[5] == '' then return 'invalid' end
    local live, lease = pcall(cjson.decode, redis.call('GET', KEYS[2]) or '')
    if not live or type(lease)~='table' or lease.schemaVersion~=1 or lease.approved~=true or redis.call('PTTL', KEYS[2])<=0
        or lease.generation~=ARGV[1] or lease.serverRunId~=ARGV[2] or lease.authWatermark~=ARGV[5]
        or lease.dmsWatermark~=ARGV[4] or type(ARGV[6])~='string' or #ARGV[6]~=32 or lease.leaseId~=ARGV[6] then return 'stale' end
    redis.call('SET', KEYS[1], cjson.encode({schemaVersion=1, state='ready', generation=ARGV[1],
        serverRunId=ARGV[2], dmsWatermark=ARGV[4], authWatermark=ARGV[5], authRecoveryLeaseId=ARGV[6]}))
    return 'ready'
end
if ARGV[3] ~= 'chunk' then return 'invalid' end
local stage = redis.call('GET', KEYS[2])
if not stage or #stage > 2097152 then return 'invalid' end
local valid, entries = pcall(cjson.decode, stage)
if not valid or type(entries) ~= 'table' or #entries > 32 then return 'invalid' end
for _, entry in ipairs(entries) do
    if type(entry.key) ~= 'string' or string.sub(entry.key,1,4) ~= 'dms:'
        or entry.value ~= cjson.null and type(entry.value) ~= 'string' then return 'invalid' end
end
for _, entry in ipairs(entries) do
    if entry.value == cjson.null then redis.call('DEL', entry.key)
    else redis.call('SET', entry.key, entry.value) end
end
return 'chunk'
