local raw = redis.call('GET', KEYS[1])
local ok, incoming = pcall(cjson.decode, ARGV[1])
if not ok or type(incoming) ~= 'table' or type(incoming.version) ~= 'number' then return 'invalid' end
if raw then
    local valid, current = pcall(cjson.decode, raw)
    if not valid or type(current) ~= 'table' or type(current.version) ~= 'number' then return 'invalid' end
    if current.version >= incoming.version then return 'existing' end
end
redis.call('SET', KEYS[1], ARGV[1])
return 'scope'
