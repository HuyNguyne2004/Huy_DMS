if #KEYS > 32 then return 'invalid' end
local values = {}
local bytes = 0
for _, key in ipairs(KEYS) do
    if string.sub(key,1,10) ~= 'dms:scope:' then return 'invalid' end
    local value = redis.call('GET',key)
    bytes = bytes + #(value or '')
    if bytes > 1048576 then return 'invalid' end
    values[#values+1] = value or cjson.null
end
return cjson.encode(values)
