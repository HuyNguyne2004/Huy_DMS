local t = redis.call('TYPE', KEYS[1])
if t.ok ~= 'string' then return cjson.encode({}) end
local raw = redis.call('GET', KEYS[1])
if not raw then return cjson.encode({}) end
local ok, meta = pcall(cjson.decode, raw)
if not ok or type(meta) ~= 'table' or meta.generation == nil then return cjson.encode({}) end
return raw
