-- Only built-in functions are permitted. Configuration is numeric data, never Lua.
local allow={fake=fake, multisplit=multisplit, multidisorder=multidisorder,
    fakedsplit=fakedsplit, fakeddisorder=fakeddisorder, hostfakesplit=hostfakesplit}
local function load_plans(file)
    local result={}
    for line in io.lines(file) do
        local rule=line:match("|(.+)")
        if rule then
            local chain={}
            for part in rule:gmatch("%S+") do
                local op=part:match("^[^:]+")
                if op~="pass" then
                    local args={}
                    for word in part:gmatch(":([^:]+)") do
                        local k,v=word:match("^([^=]+)=(.*)$")
                        args[k or word]=v or ""
                    end
                    table.insert(chain,{op=assert(allow[op],op),args=args})
                end
            end
            table.insert(result,chain)
        end
    end
    return result
end
local tls=load_plans("plans.txt")
local udp=load_plans("voice.txt")
assert(#tls==32 and #udp==9)
local quic={"voice","q2","q3"}
local last={1,2,1,1}
local function rules()
    local f=io.open("active.cfg","r")
    if f then
        local a,b,c,d,media=f:read("*n","*n","*n","*n","*n")
        f:close()
        if d then last={a,b,c,d,media} end
    end
    return last
end
local function write(file,s)
    print("PL|"..file.."|"..s)
    io.stdout:flush()
end
local function run(ctx,d,chain)
    if not chain then return VERDICT_PASS end
    local old=d.arg
    local verdict=VERDICT_PASS
    for _,step in ipairs(chain) do
        d.arg={}
        for k,v in pairs(step.args) do d.arg[k]=v end
        verdict=verdict_aggregate(verdict,step.op(ctx,d))
    end
    d.arg=old
    return verdict
end
-- Keep a second exact/suffix check before any change, including the built-in probes.
local function domains(file)
    local names={}
    for line in io.lines(file) do
        local name=line:match("^%s*([%w%.%-]+)%s*$")
        if name then names[name]=true end
    end
    return names
end
local allowed={["1"]=domains("hosts.txt"),["2"]=domains("youtube.txt"),["4"]=domains("tgweb.txt")}
local function permitted(key,host)
    if type(host)~="string" or #host>253 or not host:match("^[%w%.%-]+$") or host:find("%.%.") then return false end
    local name=host:lower()
    for part in name:gmatch("[^.]+") do
        if #part>63 or part:find("^%-") or part:find("%-$") then return false end
    end
    if name:find("^%.") or name:find("%.$") then return false end
    while name do
        if key=="test" then
            if allowed["1"][name] or allowed["2"][name] then return true end
        elseif allowed[key] and allowed[key][name] then return true end
        name=name:match("^[^.]+%.(.+)$")
    end
    return false
end
local function media_host(key,host)
    return key=="2" and (host=="googlevideo.com" or host:find("%.googlevideo%.com$") or host:find("^rr?%d+%-%-%-sn%-%w[%w%-]*%.c%.youtube%.com$"))
end
if pl_selftest then
    assert(media_host("2","rr1---sn-abc.googlevideo.com"))
    assert(not media_host("2","www.youtube.com") and not media_host("test","rr1.googlevideo.com"))
    assert(not media_host("2","googlevideo.com.evil") and not media_host("2","notgooglevideo.com"))
    assert(permitted("2","www.youtube.com") and permitted("2","I.YTIMG.COM"))
    assert(permitted("1","gateway.discord.gg") and permitted("4","web.telegram.org"))
    for _,host in ipairs({"www.avito.ru","youtube.com.avito.ru","notyoutube.com","t.me.evil.org","accounts.google.com","www.googleapis.com","google.com","drive.google.com","ytimg.com.evil","www..youtube.com","dns.google","1.1.1.1",""}) do
        for _,id in ipairs({"1","2","4","test"}) do assert(not permitted(id,host)) end
    end
end
local function dispatch(ctx,d)
    if not d.outgoing or not d.track then return VERDICT_PASS end
    local st=d.track.lua_state
    local key=d.arg.key
    local host=d.track.hostname
    if key=="3" then
        if d.l7payload~="discord_ip_discovery" then return VERDICT_PASS end
    elseif key=="4" and d.dis.tcp and (d.l7payload=="mtproto_initial" or d.l7payload=="unknown") then
        -- The native profile additionally requires Telegram.exe and a Telegram DC address.
        if not d.dis.payload or #d.dis.payload~=64 then return VERDICT_PASS end
    elseif not permitted(key,host) then
        return VERDICT_PASS
    end
    local n=st.pl_index
    if n==nil or key=="3" then
        if key=="test" then
            local sport=d.dis.tcp.th_sport
            if sport<49152 then return VERDICT_PASS end
            n=1+sport%32
            write("probe"..n..".ack",tostring(sport))
        else
            local cfg=rules()
            n=cfg[tonumber(key)] or 0
            st.pl_media=key=="2" and media_host(key,host:lower())
            -- Auto only. Keep the page profile independent of the media stream.
            if n>0 and st.pl_media and cfg[5]==28 then
                n=cfg[5]
                st.pl_tcp_only=true
            end
        end
        st.pl_index=n
        if st.pl_media then write("yt.open",tostring(n+(d.dis.udp and 100 or 0))) end
        if pl_selftest and key~="test" then write("hot",key..":"..tostring(n)) end
    end
    if n<=0 then return VERDICT_PASS end
    if key=="4" and d.dis.tcp and d.l7payload~="tls_client_hello" then
        return run(ctx,d,{{op=multisplit,args={pos="1,8",payload="all"}}})
    end
    if key=="3" then
        local verdict=run(ctx,d,udp[n])
        write("rtc.discovery",tostring(n))
        return verdict
    end
    if d.dis.udp then
        if st.pl_tcp_only and d.l7payload=="quic_initial" then return VERDICT_DROP end
        if n==32 then return VERDICT_PASS end
        return run(ctx,d,{{op=fake,args={blob=quic[1+(n-1)%3],repeats="6"}}})
    end
    return run(ctx,d,tls[n])
end
function pl_select(ctx,d)
    local ok,res=pcall(dispatch,ctx,d)
    if ok then return res end
    write("pl.error",string.sub(tostring(res),1,180))
    return VERDICT_PASS
end
local init=rules();write("pl.ready",tostring(init[1]).." "..tostring(init[2]))
