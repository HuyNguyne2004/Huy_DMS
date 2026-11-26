local raw = redis.call('GET', KEYS[1])
if not raw then return '{"invalid":false,"hash":"empty","keys":[],"count":0,"nextOffset":0}' end
if #raw > 2097152 then return '{"invalid":true}' end
local ok, header = pcall(cjson.decode, raw)
if not ok or type(header) ~= 'table' then return '{"invalid":true}' end
local offset = tonumber(ARGV[1]) or 0
if offset < 0 or offset % 256 ~= 0 then return '{"invalid":true}' end
local count, hash, shard
if header.schemaVersion == nil then
    if string.sub(raw, 1, 1) ~= '[' then return '{"invalid":true}' end
    -- Bounded legacy manifests are accepted during explicit recovery/cutover.
    count, hash, shard = #header, redis.sha1hex(raw), {}
    for i = offset + 1, math.min(count, offset + 256) do table.insert(shard, header[i]) end
else
    if #raw > 512 or header.schemaVersion ~= 1 or type(header.count) ~= 'number' or header.count < 0 or header.count % 1 ~= 0
        or type(header.hash) ~= 'string' or #header.hash ~= 64 or string.find(header.hash, '[^0-9a-f]')
        or header.shardCount ~= math.ceil(header.count / 256) then return '{"invalid":true}' end
    count, hash, shard = header.count, header.hash, {}
    if offset < count then
        local value = redis.call('GET', KEYS[1] .. ':shard:' .. hash .. ':' .. math.floor(offset / 256))
        if not value or #value > 150000 then return '{"invalid":true}' end
        local valid
        valid, shard = pcall(cjson.decode, value)
        if not valid or type(shard) ~= 'table' or #shard ~= math.min(256, count - offset) then return '{"invalid":true}' end
    end
end
if ARGV[2] and ARGV[2] ~= '' and ARGV[2] ~= hash then return '{"invalid":true}' end
for _, key in ipairs(shard) do if type(key) ~= 'string' or #key > 512 then return '{"invalid":true}' end end
return cjson.encode({invalid=false, hash=hash, keys=shard, count=count, nextOffset=math.min(count, offset + 256)})
