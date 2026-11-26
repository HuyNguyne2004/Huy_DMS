if #ARGV[1] > 150000 then return 'invalid' end
if ARGV[2] == 'persistent' then redis.call('SET', KEYS[1], ARGV[1])
else redis.call('SET', KEYS[1], ARGV[1], 'EX', 3600) end
return 'staged'
