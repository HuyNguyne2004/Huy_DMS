local t = redis.call('TYPE', KEYS[1])
if t.ok ~= 'string' then return 'not-ready' end
local metaRaw = redis.call('GET', KEYS[1])
local meta = nil
if metaRaw then
    local ok, decoded = pcall(cjson.decode, metaRaw)
    if ok and type(decoded) == 'table' then meta = decoded end
end
if meta == nil
    or meta.generation ~= ARGV[1]
    or meta.state ~= 'ready'
    or meta.serverRunId ~= ARGV[2]
    or tostring(meta.schemaVersion) ~= '1' then
    return 'not-ready'
end

local currentRaw = redis.call('GET', KEYS[2])
local current = nil
if currentRaw then
    local ok, value = pcall(cjson.decode, currentRaw)
    if not ok or type(value) ~= 'table' then
        return 'invalid-scope'
    end
    current = value
end

if current and current.updating == true then
    if current.operationId == ARGV[3] and tonumber(current.version) == tonumber(ARGV[4]) then
        return 'started'
    end
    return 'busy'
end

local currentVersion = current and tonumber(current.version) or 0
if tonumber(ARGV[4]) <= currentVersion then
    return 'stale-version'
end

redis.call('SET', KEYS[3], currentRaw or '')
redis.call(
    'SET',
    KEYS[2],
    cjson.encode({
        version = tonumber(ARGV[4]),
        updating = true,
        complete = current ~= nil and current.complete == true,
        operationId = ARGV[3]
    })
)
return 'started'
