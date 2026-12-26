// JavaScript for Automation. Everything below runs locally in the macOS app.
// The shell owns the admin credential. The view receives only bounded replies.
function phoneOrigin(input) {
    const value = input.trim().replace(/\/$/, '');
    const parts = /^https:\/\/([a-z0-9][a-z0-9.-]*|\[[a-f0-9:.]+\])(?::([0-9]{1,5}))?$/i.exec(value);
    if (!parts || value.length > 300 || (parts[2] && (+parts[2] < 1 || +parts[2] > 65535))) return null;
    return 'https://' + parts[1].toLowerCase() + (parts[2] && +parts[2] !== 443 ? ':' + Number(parts[2]) : '');
}

function invitationFor(origin, reply, now) {
    if (phoneOrigin(origin) !== origin || typeof reply.secret !== 'string' || !/^[A-Za-z0-9_-]{43}$/.test(reply.secret)
        || !Number.isSafeInteger(reply.expiresAt) || reply.expiresAt <= now || reply.expiresAt > now + 300000) {
        throw Error('Invalid invitation');
    }
    return {
        expiresAt: reply.expiresAt,
        link: 'codexmobile://pair?v=1&origin=' + encodeURIComponent(origin) + '&secret=' + reply.secret
    };
}

function phonesFrom(reply) {
    if (!Array.isArray(reply.devices) || reply.devices.length > 32) throw Error('Invalid phones');
    const seen = new Set();
    return reply.devices.map(function (device) {
        if (!device || typeof device.name !== 'string' || typeof device.id !== 'string' || seen.has(device.id)
            || !/^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/.test(device.id)) throw Error('Invalid phone');
        seen.add(device.id);
        const label = device.name.replace(/[\u0000-\u001f\u007f-\u009f\u202a-\u202e\u2066-\u2069]/g, ' ').trim().slice(0, 40);
        return { id: device.id, name: label || 'Android' };
    });
}

function connectionState(report) {
    if (!report || report.apiVersion !== 1) return 'offline';
    if (report.storage !== 'ready') return 'storage';
    return report.source === 'ready' ? 'ready' : 'source';
}

function run(argv) {
    ObjC.import('Cocoa');
    ObjC.import('Quartz');
    const folder = argv[0];
    const ru = /^ru\b/i.test(ObjC.unwrap($.NSLocale.preferredLanguages.firstObject));
    const tr = (en, russian) => ru ? russian : en;
    const app = $.NSApplication.sharedApplication;
    app.setActivationPolicy(0);
    const actions = [];
    let server = null, pending = null, stopping = false, verified = false, nextPoll = 0;
    let phones = [], invitation = null, clipboardChange = null;
    let startupError = '';
    const rect = $.NSMakeRect;
    const win = $.NSWindow.alloc.initWithContentRectStyleMaskBackingDefer(rect(0, 0, 704, 548), 7, 2, false);
    win.title = 'Codex Mobile';
    win.releasedWhenClosed = false;
    win.sharingType = 0;
    const view = win.contentView;
    function showNotice(title, explanation, confirm) {
        const alert = $.NSAlert.alloc.init;
        alert.messageText = title;
        alert.informativeText = explanation;
        alert.addButtonWithTitle(confirm ? tr('Cancel', 'Отмена') : 'OK');
        if (confirm) alert.addButtonWithTitle(confirm);
        return alert.runModal === 1001;
    }
    const busyExit = () => {
        if (!server && !pending) return false;
        showNotice(tr('Codex Mobile is still running', 'Codex Mobile работает'),
            tr('Minimize the window to stay connected. To quit, wait for the current check and stop the server started here.',
                'Сверните окно, чтобы сохранить связь. Для выхода дождитесь проверки и остановите запущенный здесь сервер.'));
        return true;
    };
    ObjC.registerSubclass({
        name: 'CodexMobileControls', superclass: 'NSObject',
        protocols: ['NSWindowDelegate', 'NSApplicationDelegate'],
        methods: {
            'press:': { types: ['void', ['id']], implementation: sender => actions[sender.tag]() },
            'pulse:': { types: ['void', ['id']], implementation: () => tick() },
            'applicationShouldTerminate:': { types: ['unsigned long', ['id']], implementation: () => busyExit() ? 0 : 1 },
            'applicationWillTerminate:': { types: ['void', ['id']], implementation: () => clearInvitation() },
            'windowShouldClose:': { types: ['bool', ['id']], implementation: function () {
                if (server || pending) { win.miniaturize(null); return false; }
                app.terminate(null);
                return false;
            } }
        }
    });
    const controls = $.CodexMobileControls.alloc.init;
    app.delegate = controls;
    win.delegate = controls;
    function label(value, x, y, width, height, size, bold) {
        const field = $.NSTextField.wrappingLabelWithString(value);
        field.frame = rect(x, y, width, height);
        field.font = bold ? $.NSFont.boldSystemFontOfSize(size) : $.NSFont.systemFontOfSize(size);
        field.textColor = bold ? $.NSColor.labelColor : $.NSColor.secondaryLabelColor;
        view.addSubview(field);
        return field;
    }
    function button(title, x, y, width, callback) {
        const item = $.NSButton.buttonWithTitleTargetAction(title, controls, 'press:');
        item.frame = rect(x, y, width, 34);
        item.tag = actions.push(callback) - 1;
        view.addSubview(item);
        return item;
    }
    function divider(y) {
        const box = $.NSBox.alloc.initWithFrame(rect(26, y, 652, 1));
        box.boxType = 2;
        view.addSubview(box);
    }
    const bar = $.NSMenu.alloc.init;
    function menu(title, entries) {
        const item = $.NSMenuItem.alloc.init;
        const submenu = $.NSMenu.alloc.initWithTitle(title);
        bar.addItem(item);
        item.submenu = submenu;
        entries.forEach(entry => submenu.addItemWithTitleActionKeyEquivalent(entry[0], entry[1], entry[2]));
    }
    menu('Codex Mobile', [[tr('Quit Codex Mobile', 'Завершить Codex Mobile'), 'terminate:', 'q']]);
    menu(tr('Edit', 'Правка'), [
        [tr('Cut', 'Вырезать'), 'cut:', 'x'], [tr('Copy', 'Копировать'), 'copy:', 'c'],
        [tr('Paste', 'Вставить'), 'paste:', 'v'], [tr('Select All', 'Выбрать всё'), 'selectAll:', 'a']
    ]);
    app.mainMenu = bar;

    const heading = label(tr('Checking this Mac…', 'Проверяем Mac…'), 26, 490, 435, 34, 23, true);
    const detail = label('', 26, 439, 650, 46, 13);
    const power = button(tr('Start', 'Запустить'), 476, 489, 106, togglePower);
    const refresh = button(tr('Refresh', 'Обновить'), 580, 489, 102, refreshState);
    divider(431);
    label(tr('Add a phone', 'Подключить телефон'), 26, 389, 395, 27, 17, true);
    label(tr('Install Codex Mobile on Android first. Enter the HTTPS address that routes your phone to this Mac.',
        'Сначала установите Codex Mobile на Android. Введите HTTPS-адрес этого Mac, доступный телефону.'), 26, 334, 387, 52, 13);
    const address = $.NSTextField.alloc.initWithFrame(rect(27, 300, 385, 29));
    address.placeholderString = 'https://mac.example.com';
    address.setAccessibilityLabel(tr('Phone HTTPS address', 'HTTPS-адрес для телефона'));
    view.addSubview(address);
    const generate = button(tr('Create QR code', 'Создать QR-код'), 20, 253, 190, issue);
    button(tr('Address setup', 'Как получить адрес'), 212, 253, 203, () => {
        showNotice(tr('Connect this Mac over HTTPS', 'Доступ к Mac по HTTPS'),
            tr('Use an existing HTTPS proxy with a certificate trusted by Android. The Mac must stay on. Ask the person managing your network to follow “Connect Android” in README.md next to the app.',
                'Нужен HTTPS-адрес с сертификатом, которому доверяет Android. Mac должен оставаться включённым. Попросите администратора сети выполнить шаги «Connect Android» из README.md рядом с приложением.'));
    });
    const feedback = label('', 26, 160, 386, 83, 13);
    const photo = $.NSImageView.alloc.initWithFrame(rect(435, 180, 236, 236));
    photo.setAccessibilityLabel(tr('One-time Android pairing code', 'Одноразовый QR-код для Android'));
    view.addSubview(photo);
    const countdown = label('', 426, 150, 254, 24, 13);
    countdown.alignment = 1;
    const copy = button(tr('Copy link', 'Копировать ссылку'), 430, 112, 246, copyInvitation);
    const hide = button(tr('Hide code', 'Скрыть код'), 20, 111, 190, () => {
        clearInvitation();
        feedback.stringValue = tr('Hidden. The link still expires at its original time.', 'Код скрыт. Срок действия ссылки не изменился.');
    });
    divider(100);
    const devicesTitle = label(tr('Phones', 'Телефоны'), 26, 62, 648, 26, 17, true);
    const picker = $.NSPopUpButton.alloc.initWithFramePullsDown(rect(21, 21, 441, 32), false);
    picker.setAccessibilityLabel(tr('Connected phones', 'Подключённые телефоны'));
    view.addSubview(picker);
    const revoke = button(tr('Revoke access…', 'Отозвать доступ…'), 467, 20, 215, revokeSelected);

    function launch(command, input) {
        const task = $.NSTask.alloc.init;
        task.launchPath = folder + '/start.sh';
        task.arguments = [command];
        const output = $.NSPipe.pipe;
        task.standardOutput = output;
        task.standardError = output;
        const pipe = $.NSPipe.pipe;
        task.standardInput = pipe;
        task.launch;
        if (input) pipe.fileHandleForWriting.writeData($(input + '\n').dataUsingEncoding($.NSUTF8StringEncoding));
        pipe.fileHandleForWriting.closeFile;
        return { task, output };
    }
    function readResult(job) {
        const bytes = job.output.fileHandleForReading.readDataToEndOfFile;
        return ObjC.unwrap($.NSString.alloc.initWithDataEncoding(bytes, $.NSUTF8StringEncoding)) || '';
    }
    function request(command, input, complete) {
        if (pending) return;
        try {
            pending = launch(command, input);
            pending.complete = complete;
        } catch (_) { complete(null, ''); }
        updateButtons();
    }
    function updateButtons() {
        const available = !pending && !stopping;
        power.title = server ? tr('Stop', 'Остановить') : tr('Start', 'Запустить');
        power.enabled = available && (server !== null || !verified);
        refresh.enabled = available;
        generate.enabled = available && canPair;
        revoke.enabled = available && verified && phones.length > 0;
        picker.enabled = phones.length > 0 && available;
        copy.enabled = invitation !== null;
        hide.hidden = !invitation;
        address.editable = !pending && !invitation;
    }
    function displayPhones(rows) {
        const selected = phones[picker.indexOfSelectedItem];
        phones = rows || [];
        picker.removeAllItems;
        if (!rows) picker.addItemWithTitle(tr('List unavailable', 'Список недоступен'));
        else if (!rows.length) picker.addItemWithTitle(tr('No phones connected yet', 'Телефоны пока не подключены'));
        phones.forEach(phone => picker.addItemWithTitle(phone.name + '   ·   ' + phone.id));
        const index = selected ? phones.findIndex(phone => phone.id === selected.id) : -1;
        if (index >= 0) picker.selectItemAtIndex(index);
        devicesTitle.stringValue = tr('Phones', 'Телефоны') + (rows ? '  ·  ' + phones.length : '');
    }
    function loadPhones(complete) {
        request('ui-devices', null, data => {
            let rows = null;
            try { rows = phonesFrom(data); } catch (_) {}
            displayPhones(rows);
            if (complete) complete(rows);
        });
    }
    function revokeSelected() {
        const phone = phones[picker.indexOfSelectedItem];
        if (!phone || pending || !showNotice(tr('Revoke access?', 'Отозвать доступ?'),
            phone.name + '\n' + phone.id + '\n\n' + tr('You will need a new invitation to connect this phone again.',
                'Для повторного подключения понадобится новая ссылка.'), tr('Revoke', 'Отозвать'))) return;
        const contains = rows => rows && rows.some(row => row.id === phone.id);
        const uncertain = tr('Revocation not confirmed. Refresh the list.', 'Отзыв не подтверждён. Обновите список.');
        loadPhones(before => {
            if (!contains(before)) { feedback.stringValue = uncertain; return; }
            request('ui-revoke', phone.id, result => loadPhones(after => {
                feedback.stringValue = result && result.revoked === true && after && !contains(after)
                    ? tr('Access revoked.', 'Доступ отозван.') : uncertain;
            }));
        });
    }
    function clearInvitation() {
        if (clipboardChange !== null && $.NSPasteboard.generalPasteboard.changeCount === clipboardChange)
            $.NSPasteboard.generalPasteboard.clearContents;
        clipboardChange = null;
        invitation = null;
        photo.image = null;
        countdown.stringValue = '';
        updateButtons();
    }
    function copyInvitation() {
        if (!invitation || invitation.expiresAt <= Date.now()) { clearInvitation(); return; }
        const board = $.NSPasteboard.generalPasteboard;
        board.clearContents;
        if (board.setStringForType(invitation.link, $.NSPasteboardTypeString)) {
            clipboardChange = board.changeCount;
            feedback.stringValue = tr('Copied on this Mac. Keep the link private. Paste it on the phone and confirm the address.',
                'Ссылка скопирована на Mac. Храните её в тайне. Вставьте на телефоне и подтвердите адрес.');
        } else feedback.stringValue = tr('Copy failed. Scan the code instead.', 'Скопировать не удалось. Отсканируйте код.');
    }
    function qrImage(link) {
        const filter = $.CIFilter.filterWithName('CIQRCodeGenerator');
        filter.setValueForKey($(link).dataUsingEncoding($.NSUTF8StringEncoding), 'inputMessage');
        filter.setValueForKey('M', 'inputCorrectionLevel');
        const bitmap = $.NSBitmapImageRep.alloc.initWithCIImage(filter.outputImage);
        const width = bitmap.pixelsWide;
        if (!(width > 0 && width <= 220)) throw Error('QR unavailable');
        const size = width * Math.floor(236 / (width + 8));
        const margin = Math.floor((236 - size) / 2);
        const image = $.NSImage.alloc.initWithSize($.NSMakeSize(236, 236));
        image.lockFocus;
        try {
            $.NSColor.whiteColor.setFill;
            $.NSBezierPath.fillRect(rect(0, 0, 236, 236));
            $.NSGraphicsContext.currentContext.imageInterpolation = 1;
            bitmap.drawInRect(rect(margin, margin, size, size));
        } finally { image.unlockFocus; }
        return image;
    }
    function issue() {
        const origin = phoneOrigin(ObjC.unwrap(address.stringValue));
        if (!origin) {
            feedback.stringValue = tr('Enter just the HTTPS address, for example https://mac.example.com.',
                'Введите только HTTPS-адрес, например https://mac.example.com.');
            return;
        }
        clearInvitation();
        address.stringValue = origin;
        feedback.stringValue = tr('Checking the address from this Mac…', 'Проверяем адрес с этого Mac…');
        request('ui-pair', origin, (reply, error) => {
            try { invitation = invitationFor(origin, reply, Date.now()); }
            catch (_) {
                feedback.stringValue = error.includes('Block /internal/')
                    ? tr('Ask your network administrator to block public access to /internal/.',
                        'Попросите администратора сети закрыть доступ извне к /internal/.')
                    : tr('Check the HTTPS address, certificate and proxy, then refresh the Mac status.',
                        'Проверьте HTTPS-адрес, сертификат и прокси. Затем обновите состояние Mac.');
                return;
            }
            try {
                photo.image = qrImage(invitation.link);
                feedback.stringValue = tr('Scan this code in Codex Mobile and confirm the address. Keep the code private. Refresh Phones after connecting.',
                    'Отсканируйте код в Codex Mobile и подтвердите адрес. Не показывайте код другим. После подключения обновите список телефонов.');
            } catch (_) {
                feedback.stringValue = tr('QR unavailable. Copy the private link and paste it in Codex Mobile.',
                    'QR-код недоступен. Скопируйте приватную ссылку и вставьте её в Codex Mobile.');
            }
        });
    }
    let canPair = false;
    function refreshState() {
        request('status', null, report => {
            const state = connectionState(report);
            verified = state !== 'offline';
            canPair = state === 'ready';
            heading.stringValue = canPair ? tr('Mac is ready', 'Mac готов к подключению')
                : verified ? tr('Check Codex', 'Проверьте Codex')
                : server ? tr('Starting…', 'Запуск…') : tr('Server unavailable', 'Сервер недоступен');
            detail.stringValue = canPair ? (server
                ? tr('Keep this Mac on. You can minimize this window.', 'Оставьте Mac включённым. Окно можно свернуть.')
                : tr('Running outside this window. Stop it where you started it.', 'Сервер запущен отдельно. Остановить его можно там, где он был запущен.'))
                : state === 'source' ? tr('Sign in to Codex CLI and check the App Server daemon.', 'Войдите в Codex CLI и проверьте службу App Server.')
                : state === 'storage' ? tr('Check access to server storage.', 'Проверьте доступ к хранилищу сервера.')
                : server ? tr('Waiting for this Mac to respond…', 'Ждём ответа от Mac…')
                : startupError || tr('Start the server to connect Android. If already running, check your port and refresh.',
                    'Чтобы подключить Android, запустите сервер. Если он уже работает, проверьте порт и обновите статус.');
            if (!canPair) clearInvitation();
            if (verified) loadPhones();
            else displayPhones(null);
            nextPoll = Date.now() + (server && !canPair ? 3000 : 30000);
        });
    }
    function togglePower() {
        if (server) {
            if (!showNotice(tr('Stop this server?', 'Остановить сервер?'),
                tr('Phones will lose access until it restarts. Finish mobile work first. Pairings are kept.',
                    'Сначала завершите работу на телефоне. Доступ возобновится после запуска. Привязка сохранится.'),
                tr('Stop', 'Остановить'))) return;
            clearInvitation();
            stopping = true;
            heading.stringValue = tr('Stopping…', 'Остановка…');
            if (server.task.isRunning) server.task.terminate;
        } else if (!verified) {
            startupError = '';
            try {
                server = launch('ui-run');
                heading.stringValue = tr('Starting…', 'Запуск…');
                nextPoll = Date.now() + 1200;
            } catch (_) {
                detail.stringValue = tr('Open the app next to start.sh in the original folder.', 'Откройте приложение в исходной папке рядом со start.sh.');
            }
        }
        updateButtons();
    }
    function tick() {
        if (pending && !pending.task.isRunning) {
            const job = pending;
            pending = null;
            const result = readResult(job);
            let reply = null;
            try { if (job.task.terminationStatus === 0) reply = JSON.parse(result); } catch (_) {}
            job.complete(reply, result);
            updateButtons();
        }
        if (server && !server.task.isRunning && !pending) {
            const reason = readResult(server);
            startupError = stopping ? tr('Stopped. Your phones are still paired.', 'Сервер остановлен. Привязки сохранены.')
                : reason.includes('ASP.NET') ? tr('Install both Arm64 .NET 10 runtimes. See README.md.', 'Установите обе среды .NET 10 Arm64 по инструкции README.md.')
                : reason.includes('port is already') ? tr('The port is in use. Check the existing server.', 'Порт занят. Проверьте уже запущенный сервер.')
                : tr('Check Codex CLI, the daemon and the runtime prerequisites in README.md.', 'Проверьте Codex CLI, службу и требования к запуску в README.md.');
            stopping = false;
            server = null;
            nextPoll = 0;
        }
        if (invitation) {
            const left = Math.ceil((invitation.expiresAt - Date.now()) / 1000);
            if (left <= 0) {
                clearInvitation();
                feedback.stringValue = tr('Code expired. Create a new code.', 'Срок действия истёк. Создайте новый код.');
            } else countdown.stringValue = tr('Expires in ', 'Осталось ') + Math.floor(left / 60) + ':' + ('0' + left % 60).slice(-2);
        }
        if (!stopping && !pending && Date.now() >= nextPoll) refreshState();
    }
    displayPhones(null);
    refreshState();
    win.center;
    win.makeKeyAndOrderFront(null);
    app.activateIgnoringOtherApps(true);
    $.NSTimer.scheduledTimerWithTimeIntervalTargetSelectorUserInfoRepeats(0.25, controls, 'pulse:', null, true);
    app.run;
}
