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
        local a,b,c,d,media,auto_voice=f:read("*n","*n","*n","*n","*n","*n")
        local count=f:read("*n") or 0
        local routes={}
        if count>0 and count<=12 then
            for i=1,count do
                local x,y,profile,expires,prefer=f:read("*n","*n","*n","*n","*n")
                if not prefer then break end
                if ((profile>=1 and profile<=32) or (profile>=101 and profile<=132)) and profile%1==0 then
                    routes[#routes+1]={x,y,profile,expires,prefer}
                end
            end
        end
        f:close()
        if d then last={a,b,c,d,media,auto_voice,routes} end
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
    if key~="2" or type(host)~="string" or #host>86 then return false end
    local label,sn,suffix=host:match("^(rr?%d%d?%d?%-%-%-sn%-([a-z0-9%-]*[a-z0-9]))%.(.+)$")
    return label and #label<=63 and #sn>=4 and #sn<=53 and
        (suffix=="googlevideo.com" or suffix=="c.youtube.com")
end
local browser_session=os.getenv("ECHIZAP_YANDEX_SESSION")
local function verified_browser(d)
    if not browser_session or #browser_session~=32 or not browser_session:match("^[0-9a-f]+$") or not d.dis.tcp then return false end
    local ip,port=host_ip(d),d.dis.tcp.th_sport
    if type(ip)~="string" or not ip:match("^%d+%.%d+%.%d+%.%d+$") or not port then return false end
    local pipe=string.char(92,92,46,92).."pipe"..string.char(92).."EZ-"..browser_session.."-"..ip.."-"..tostring(port)
    local f=io.open(pipe,"rb")
    if not f then return false end
    f:close()
    return true
end
-- Match only after permitted() and media_host(). This index is not a host gate.
local function media_plan(cfg,host,ip,now,d)
    if ip and cfg[7] and #cfg[7]>0 then
        local name=host.."|"..ip
        local a,b=7,13
        for i=1,#name do
            local c=name:byte(i)
            a=(a*131+c)%2147483647
            b=(b*257+c)%2147483629
        end
        for _,r in ipairs(cfg[7]) do
            if r[1]==a and r[2]==b and r[4]>now then
                if r[3]>100 then
                    if not d or not d.dis.tcp then return cfg[5],false end
                    local state=d.track.lua_state
                    if not state.pl_browser and not verified_browser(d) then return cfg[5],false end
                    state.pl_browser=true
                    return r[3]-100,false
                end
                return r[3],(r[5] or 0)>now
            end
        end
    end
    return cfg[5],false
end
if pl_selftest then
    local h="rr2---sn-1234-ab.googlevideo.com"
    local cfg={[5]=14,[7]={{214363069,1863027251,28,101}}}
    assert(media_host("2",h) and not media_host("2","redirector.googlevideo.com"))
    assert(media_host("2","r1---sn-abcd.c.youtube.com"))
    assert(not media_host("2","rr1---sn-abc.googlevideo.com"))
    assert(not media_host("2","rr1234---sn-abcd.googlevideo.com"))
    assert(not media_host("2","rr123---sn-abcd-.googlevideo.com"))
    assert(media_plan(cfg,h,"93.184.216.34",100)==28)
    assert(not select(2,media_plan(cfg,h,"93.184.216.34",99)))
    cfg[7][1][5]=100
    assert(select(2,media_plan(cfg,h,"93.184.216.34",99)))
    assert(not select(2,media_plan(cfg,h,"93.184.216.34",100)))
    assert(media_plan(cfg,h,"93.184.216.35",100)==14)
    assert(media_plan(cfg,"rr1---sn-1234-ab.googlevideo.com","93.184.216.34",100)==14)
    assert(not select(2,media_plan(cfg,h,"93.184.216.34",101)))
    cfg[7][1][3]=128
    assert(media_plan(cfg,h,"93.184.216.34",99)==14)
    assert(media_plan(cfg,h,"93.184.216.34",99,{dis={udp={}}})==14)
    local browser={dis={tcp={}},track={lua_state={pl_browser=true}}}
    assert(media_plan(cfg,h,"93.184.216.34",99,browser)==28)
    assert(not select(2,media_plan(cfg,h,"93.184.216.34",99,browser)))
    assert(not media_host("2","www.youtube.com") and not media_host("test","rr1.googlevideo.com"))
    assert(not media_host("2","googlevideo.com.evil") and not media_host("2","notgooglevideo.com"))
    assert(permitted("2","www.youtube.com") and permitted("2","I.YTIMG.COM"))
    assert(permitted("1","gateway.discord.gg") and permitted("4","web.telegram.org"))
    for _,host in ipairs({"www.avito.ru","youtube.com.avito.ru","notyoutube.com","t.me.evil.org","accounts.google.com","www.googleapis.com","google.com","drive.google.com","ytimg.com.evil","www..youtube.com","dns.google","1.1.1.1",""}) do
        for _,id in ipairs({"1","2","4","test"}) do assert(not permitted(id,host)) end
    end
end
-- Discord sends its own 74-byte discovery retries at about +1 and +3 s.
-- Change only the plan for those retries on this flow. No added requests,
-- no timer, and never touch packets carrying audio or video.
-- On a new socket the first discovery can reach the peer before the
-- engine identifies the process. Keep a plain pass out of the first retry.
local voice_fallbacks={{8,4},{7,5},{8,9},{2,8},{2,7},{3,9},{5,2},{4,1},{6,3}}
local function voice_plan(st,base,auto,payload,now)
    if base<1 or base>9 or not auto then
        st.pl_voice_at=nil
        return base,base
    end
    -- The four bytes distinguish a fresh discovery on a reused UDP socket.
    -- They stay in the flow table and are never logged.
    local key=payload:sub(5,8)
    local elapsed=now-(st.pl_voice_at or now)
    if not st.pl_voice_at or st.pl_voice_key~=key or elapsed<0 or elapsed>=5.5 then
        st.pl_voice_key,st.pl_voice_at,st.pl_voice_base=key,now,base
        return base,base
    end
    local primary=st.pl_voice_base
    local index=elapsed>=2.25 and 2 or elapsed>=0.65 and 1 or nil
    return primary,index and voice_fallbacks[primary][index] or primary
end
if pl_selftest then
    for i=1,9 do
        local state={}
        local _,a=voice_plan(state,i,true,"00001111",0)
        local _,b=voice_plan(state,i,true,"00001111",1.01)
        local _,c=voice_plan(state,i,true,"00001111",3.02)
        assert(a==i and b~=9 and b~=a and c~=a and b~=c and udp[b] and udp[c])
        assert(select(2,voice_plan(state,i,false,"00001111",3.1))==i)
    end
end
local function dispatch(ctx,d)
    if not d.outgoing or not d.track then return VERDICT_PASS end
    local st=d.track.lua_state
    local key=d.arg.key
    local host=d.track.hostname
    if key=="3" then
        local payload=d.dis.payload
        if d.l7payload~="discord_ip_discovery" or not d.dis.udp or not payload
            or #payload~=74 or payload:sub(1,4)~="\0\1\0\70" then return VERDICT_PASS end
        local cfg=rules()
        local sec,ns=clock_gettime()
        local primary,n=voice_plan(st,cfg[3] or 0,cfg[6]==1,payload,sec+ns/1000000000)
        if n<1 or n>9 then return VERDICT_PASS end
        local verdict=run(ctx,d,udp[n])
        write("rtc.discovery",tostring(primary).."|"..tostring(n))
        if pl_selftest then write("hot",key..":"..tostring(n)) end
        return verdict
    elseif key=="4" and d.dis.tcp and (d.l7payload=="mtproto_initial" or d.l7payload=="unknown") then
        -- The native profile additionally requires Telegram.exe and a Telegram DC address.
        if not d.dis.payload or #d.dis.payload~=64 then return VERDICT_PASS end
    elseif not permitted(key,host) then
        return VERDICT_PASS
    end
    if d.arg.onlymedia and (not media_host(key,host:lower()) or
        (not st.pl_browser and not verified_browser(d))) then return VERDICT_PASS end
    if d.arg.onlymedia then st.pl_browser=true end
    local n=st.pl_index
    -- A browser can reuse a UDP socket for a fresh QUIC Initial. Never keep
    -- an earlier preference past its expiry or transfer it to another name.
    if n==nil or (key=="2" and d.dis.udp) then
        st.pl_tcp_only=false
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
            if n>0 and st.pl_media and cfg[5] and cfg[5]>=1 and cfg[5]<=32 then
                -- Let QUIC run until TCP has been verified for this exact route.
                n,st.pl_tcp_only=media_plan(cfg,host:lower(),host_ip(d),os.time(),d)
            end
        end
        st.pl_index=n
        if st.pl_media then
            local port=d.dis.tcp and d.dis.tcp.th_sport or (not st.pl_tcp_only and d.dis.udp and d.dis.udp.uh_sport) or 0
            write("yt.open",tostring(n+(d.dis.udp and 100 or 0)).."|"..host:lower().."|"..(host_ip(d) or "").."|"..port)
        end
        if pl_selftest and key~="test" then write("hot",key..":"..tostring(n)) end
    end
    if n<=0 then return VERDICT_PASS end
    if key=="4" and d.dis.tcp and d.l7payload~="tls_client_hello" then
        return run(ctx,d,{{op=multisplit,args={pos="1,8",payload="all"}}})
    end
    if d.dis.udp then
        if key=="2" and st.pl_media and st.pl_tcp_only and d.l7payload=="quic_initial" then return VERDICT_DROP end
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
