redis.call('SET', KEYS[1], cjson.encode({
    generation = ARGV[1],
    state = 'ready',
    serverRunId = ARGV[2],
    schemaVersion = tonumber(ARGV[3])
}))
return 'OK'
