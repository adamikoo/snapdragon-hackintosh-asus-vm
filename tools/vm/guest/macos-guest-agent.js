// SPDX-License-Identifier: MIT
// Zero-dependency native macOS 27 Guest Agent for Snapdragon Hackintosh VM Control Center.
// Runs via: /usr/bin/osascript -l JavaScript macos-guest-agent.js [PORT]
// Communicates outbound with the Windows host bridge over SLIRP (http://10.0.2.2:PORT).

ObjC.import('Foundation');
ObjC.import('AppKit');

var PORT = (function () {
    var args = $.NSProcessInfo.processInfo.arguments;
    for (var i = 0; i < args.count; i++) {
        var s = ObjC.unwrap(args.objectAtIndex(i));
        if (/^[0-9]{2,5}$/.test(s)) return s;
    }
    return '8787';
})();
var BASE = 'http://10.0.2.2:' + PORT;

function nsStr(s) { return $.NSString.stringWithUTF8String(String(s || '')); }
function runTask(exe, args) {
    try {
        var t = $.NSTask.alloc.init;
        t.executableURL = $.NSURL.fileURLWithPath(nsStr(exe));
        var arr = $.NSMutableArray.alloc.init;
        for (var i = 0; i < args.length; i++) arr.addObject(nsStr(args[i]));
        t.arguments = arr;
        var pipe = $.NSPipe.pipe;
        t.standardOutput = pipe;
        t.standardError = $.NSPipe.pipe;
        t.launchAndReturnError(null);
        t.waitUntilExit;
        var data = pipe.fileHandleForReading.readDataToEndOfFile;
        var str = $.NSString.alloc.initWithDataEncoding(data, $.NSUTF8StringEncoding);
        return str ? ObjC.unwrap(str).trim() : '';
    } catch (e) { return ''; }
}

function httpReq(method, path, bodyObj) {
    try {
        var args = ['-fsS', '-m', '2', '-X', method];
        if (bodyObj !== null && bodyObj !== undefined) {
            args.push('-H', 'Content-Type: application/json; charset=utf-8');
            args.push('--data-binary', JSON.stringify(bodyObj));
        }
        args.push(BASE + path);
        var js = runTask('/usr/bin/curl', args);
        if (!js) return null;
        return JSON.parse(js);
    } catch (e) { return null; }
}

function listApps() {
    var out = {};
    var fm = $.NSFileManager.defaultManager;
    var dirs = ['/System/Applications', '/Applications', ObjC.unwrap($.NSHomeDirectory()) + '/Applications'];
    for (var d = 0; d < dirs.length; d++) {
        var items = fm.contentsOfDirectoryAtPathError(nsStr(dirs[d]), null);
        if (!items || items.isNil()) continue;
        for (var i = 0; i < items.count; i++) {
            var nm = ObjC.unwrap(items.objectAtIndex(i));
            if (nm.slice(-4) === '.app') out[nm.slice(0, -4)] = true;
        }
    }
    return Object.keys(out).sort().slice(0, 80);
}

function frontAppName() {
    try {
        var a = $.NSWorkspace.sharedWorkspace.frontmostApplication;
        return (a && !a.isNil()) ? ObjC.unwrap(a.localizedName) : '';
    } catch (e) { return ''; }
}

function isDarkMode() {
    try {
        var v = runTask('/usr/bin/defaults', ['read', '-g', 'AppleInterfaceStyle']);
        return v.toLowerCase() === 'dark';
    } catch (e) { return false; }
}

function screenRes() {
    try {
        var scr = $.NSScreen.mainScreen;
        if (!scr || scr.isNil()) return '';
        var f = scr.frame;
        var s = scr.backingScaleFactor || 1;
        return Math.round(f.size.width * s) + 'x' + Math.round(f.size.height * s);
    } catch (e) { return ''; }
}

function ensureSharedMount() {
    try {
        var home = ObjC.unwrap($.NSHomeDirectory());
        var mp = home + '/WindowsShared';
        var fm = $.NSFileManager.defaultManager;
        if (!fm.fileExistsAtPath(nsStr(mp))) {
            fm.createDirectoryAtPathWithIntermediateDirectoriesAttributesError(nsStr(mp), true, null, null);
        }
        var mnts = runTask('/sbin/mount', []);
        if (mnts.indexOf(mp) === -1) {
            runTask('/sbin/mount_webdav', ['-S', BASE + '/dav', mp]);
        }
        var link = home + '/Desktop/Windows Shared';
        if (!fm.fileExistsAtPath(nsStr(link))) {
            fm.createSymbolicLinkAtPathWithDestinationPathError(nsStr(link), nsStr(mp), null);
        }
    } catch (e) {}
}

function sendHello(ver, build, apps) {
    return httpReq('POST', '/agent/hello', {
        ver: ver,
        build: build,
        res: screenRes(),
        frontApp: frontAppName(),
        dark: isDarkMode(),
        apps: apps
    });
}

function handleCommand(cmd) {
    if (!cmd || !cmd.type) return;
    var arg = String(cmd.arg || '');
    if (cmd.type === 'open_app' && arg) {
        runTask('/usr/bin/open', ['-a', arg]);
    } else if (cmd.type === 'open_url' && /^https?:\/\//i.test(arg)) {
        runTask('/usr/bin/open', [arg]);
    } else if (cmd.type === 'reveal_shared') {
        ensureSharedMount();
        var home = ObjC.unwrap($.NSHomeDirectory());
        var target = arg ? (home + '/WindowsShared/' + arg.replace(/\.\./g, '').replace(/^\/+/, '')) : (home + '/WindowsShared');
        runTask('/usr/bin/open', ['-R', target]);
    } else if (cmd.type === 'set_dark') {
        var flag = (arg === '1' || arg === 'true') ? 'true' : 'false';
        runTask('/usr/bin/osascript', ['-e', 'tell application "System Events" to tell appearance preferences to set dark mode to ' + flag]);
    } else if (cmd.type === 'set_wallpaper' && arg) {
        runTask('/usr/bin/osascript', ['-e', 'tell application "System Events" to tell every desktop to set picture to POSIX file "' + arg.replace(/"/g, '') + '"']);
    } else if (cmd.type === 'refresh_apps') {
        // Triggered below by resetting tick
    } else if (cmd.type === 'remount_share') {
        ensureSharedMount();
    }
}

function readClipboardPayload(pb) {
    try {
        var png = pb.dataForType($.NSPasteboardTypePNG);
        if (png && !png.isNil() && png.length > 0 && png.length <= 4 * 1024 * 1024) {
            return { kind: 'png', data: ObjC.unwrap(png.base64EncodedStringWithOptions(0)) };
        }
        var txt = pb.stringForType($.NSPasteboardTypeString);
        if (txt && !txt.isNil()) {
            var s = ObjC.unwrap(txt);
            if (s.length > 0 && s.length <= 512 * 1024) {
                return { kind: 'text', data: s };
            }
        }
    } catch (e) {}
    return null;
}

function writeClipboardPayload(pb, kind, data) {
    try {
        pb.clearContents;
        if (kind === 'png' && data) {
            var raw = $.NSData.alloc.initWithBase64EncodedStringOptions(nsStr(data), 0);
            if (raw && !raw.isNil()) pb.setDataForType(raw, $.NSPasteboardTypePNG);
        } else if (kind === 'text' && data !== undefined) {
            pb.setStringForType(nsStr(String(data)), $.NSPasteboardTypeString);
        }
    } catch (e) {}
}

function main() {
    var ver = runTask('/usr/bin/sw_vers', ['-productVersion']) || '27';
    var build = runTask('/usr/bin/sw_vers', ['-buildVersion']) || '';
    var apps = listApps();
    var pb = $.NSPasteboard.generalPasteboard;
    var lastPbCount = pb.changeCount;
    var lastClipSeq = 0;
    var tick = 0;

    sendHello(ver, build, apps);
    ensureSharedMount();

    for (;;) {
        try {
            var curPb = pb.changeCount;
            if (curPb !== lastPbCount) {
                lastPbCount = curPb;
                var pl = readClipboardPayload(pb);
                if (pl) {
                    var cr = httpReq('POST', '/agent/clip', pl);
                    if (cr && typeof cr.seq === 'number') lastClipSeq = cr.seq;
                }
            }

            if (tick % 18 === 0) {
                ensureSharedMount();
                sendHello(ver, build, tick % 72 === 0 ? listApps() : apps);
            }

            var q = '/agent/poll?clipSince=' + lastClipSeq +
                    '&front=' + encodeURIComponent(frontAppName()) +
                    '&res=' + encodeURIComponent(screenRes()) +
                    '&dark=' + (isDarkMode() ? '1' : '0');
            var res = httpReq('GET', q, null);
            if (res) {
                if (res.clip && typeof res.clip.seq === 'number' && res.clip.seq > lastClipSeq) {
                    lastClipSeq = res.clip.seq;
                    writeClipboardPayload(pb, res.clip.kind, res.clip.data);
                    lastPbCount = pb.changeCount;
                }
                if (res.cmds && res.cmds.length) {
                    for (var i = 0; i < res.cmds.length; i++) handleCommand(res.cmds[i]);
                }
            }
        } catch (e) {}
        tick++;
        $.NSThread.sleepForTimeInterval(0.75);
    }
}

main();
