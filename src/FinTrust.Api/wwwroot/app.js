
const $ = s => document.querySelector(s);

let token = sessionStorage.ft_token;
let user = JSON.parse(sessionStorage.ft_user || 'null');
let mode = 'login';
let chosen = null;

/* ---------- API ---------- */

const api = async (p, o = {}) => {
    o.headers = {
        ...(o.headers || {}),
        ...(token ? { Authorization: 'Bearer ' + token } : {})
    };

    const r = await fetch('/api' + p, o);

    if (!r.ok) {
        let x = {};
        try { x = await r.json(); } catch {}

        throw Error(
            x.message ||
            'Request failed: ' + r.status
        );
    }

    return r.status === 204 ? null : r.json();
};

/* ---------- HELPERS ---------- */

const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({
    '&': '&amp;',
    '<': '&lt;',
    '>': '&gt;',
    '"': '&quot;',
    "'": '&#39;'
}[c]));

function msg(t, bad = false) {
    $('#msg').innerHTML = t
        ? `<div class="notice ${bad ? 'error' : ''}">${esc(t)}</div>`
        : '';
}

function title(t, s) {
    return `<h2 class="title">${t}</h2><p class="muted">${s}</p>`;
}

/* ---------- AUTHENTICATION ---------- */

function authState() {
    token = sessionStorage.ft_token;
    user = JSON.parse(sessionStorage.ft_user || 'null');

    $('#auth').classList.toggle('hide', !!token);
    $('#content').classList.toggle('hide', !token);
    $('#nav').classList.toggle('hide', !token);

    $('#user').innerHTML = token
        ? `${esc(user.fullName)} <button onclick="logout()">Sign out</button>`
        : '';

    if (token) view('home');
}

function logout() {
    closeViewer();
    sessionStorage.clear();
    token = null;
    user = null;
    authState();
}

function setMode(m) {
    mode = m;

    $('#extra').classList.toggle('hide', m !== 'register');
    $('#loginTab').classList.toggle('active', m === 'login');
    $('#regTab').classList.toggle('active', m === 'register');

    $('#submit').textContent =
        m === 'login'
            ? 'Sign in securely'
            : 'Create my account';
}

$('#loginTab').onclick = () => setMode('login');
$('#regTab').onclick = () => setMode('register');

$('#authForm').onsubmit = async e => {
    e.preventDefault();

    const d = Object.fromEntries(new FormData(e.target));

    try {
        const x = await api('/auth/' + mode, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(d)
        });

        sessionStorage.ft_token = x.token;
        sessionStorage.ft_user = JSON.stringify(x.user);

        authState();
        msg('Signed in successfully.');

    } catch (x) {
        msg(x.message, true);
    }
};

/* ---------- NAVIGATION ---------- */

$('#nav').onclick = e => {
    const b = e.target.closest('[data-v]');
    if (b) view(b.dataset.v);
};

async function view(v) {
    document.querySelectorAll('nav button').forEach(b => {
        b.classList.toggle('active', b.dataset.v === v);
    });

    try {
        if (v === 'home') await home();
        if (v === 'products') await products();
        if (v === 'apps') await apps();
        if (v === 'notes') await notes();
        if (v === 'agent') await agent();
    } catch (e) {
        msg(e.message, true);
    }
}

/* =====================================================
   DOCUMENT VIEWER
   Works for both CUSTOMER and AGENT accounts.
===================================================== */

function closeViewer() {
    const modal = document.getElementById('docViewer');

    if (modal) {
        if (modal.dataset.url) {
            URL.revokeObjectURL(modal.dataset.url);
        }

        modal.remove();
    }
}

document.addEventListener('keydown', e => {
    if (e.key === 'Escape') closeViewer();
});

document.addEventListener('click', e => {
    const button = e.target.closest('.docview');

    if (button) {
        viewDocument(
            button.dataset.id,
            button.dataset.name
        );
    }
});

async function viewDocument(id, name) {
    closeViewer();

    if (!id || id === 'undefined') {
        msg('Document ID is missing.', true);
        return;
    }

    const modal = document.createElement('div');

    modal.id = 'docViewer';

    modal.style.cssText = `
        position:fixed;
        inset:0;
        background:rgba(0,0,0,.7);
        z-index:99999;
        display:flex;
        align-items:center;
        justify-content:center;
        padding:20px;
    `;

    modal.innerHTML = `
        <div style="
            background:white;
            border-radius:14px;
            width:min(950px,100%);
            height:min(88vh,100%);
            display:flex;
            flex-direction:column;
            overflow:hidden;
        ">

            <div style="
                display:flex;
                justify-content:space-between;
                align-items:center;
                gap:12px;
                padding:15px;
                border-bottom:1px solid #ddd;
            ">

                <strong>${esc(name || 'KYC Document')}</strong>

                <div style="display:flex;gap:12px;align-items:center">

                    <a id="docNew"
                       target="_blank"
                       rel="noopener"
                       style="display:none">
                        Open in new tab
                    </a>

                    <button type="button"
                            onclick="closeViewer()">
                        Close
                    </button>

                </div>
            </div>

            <div id="docBody" style="
                flex:1;
                overflow:auto;
                display:flex;
                align-items:center;
                justify-content:center;
                background:#f3f4f6;
            ">
                <p>Loading document...</p>
            </div>

        </div>
    `;

    modal.onclick = e => {
        if (e.target === modal) closeViewer();
    };

    document.body.appendChild(modal);

    const body = document.getElementById('docBody');

    try {
        const response = await fetch(
            `/api/documents/${encodeURIComponent(id)}/download`,
            {
                method: 'GET',
                headers: {
                    Authorization: 'Bearer ' + token
                }
            }
        );

        if (!response.ok) {
            if (response.status === 401) {
                throw Error('Session expired. Please sign in again.');
            }

            if (response.status === 403) {
                throw Error('You are not authorized to view this document.');
            }

            if (response.status === 404) {
                throw Error('Document not found in storage.');
            }

            throw Error(
                'Unable to retrieve document. Error: ' +
                response.status
            );
        }

        const blob = await response.blob();

        const contentType =
            response.headers.get('Content-Type') || blob.type;

        const url = URL.createObjectURL(blob);

        modal.dataset.url = url;

        if (contentType.includes('image/')) {

            body.innerHTML = `
                <img
                    src="${url}"
                    alt="${esc(name)}"
                    style="
                        max-width:100%;
                        max-height:100%;
                        object-fit:contain;
                    "
                >
            `;

        } else if (contentType.includes('pdf')) {

            body.innerHTML = `
                <iframe
                    src="${url}"
                    title="${esc(name)}"
                    style="
                        width:100%;
                        height:100%;
                        border:none;
                    ">
                </iframe>
            `;

        } else {

            body.innerHTML = `
                <p style="padding:24px;text-align:center">
                    Preview is unavailable for this file type.
                    Use Open in new tab to access the file.
                </p>
            `;
        }

        const link = document.getElementById('docNew');

        link.href = url;
        link.style.display = 'inline-block';

    } catch (e) {

        body.innerHTML = `
            <p style="
                padding:24px;
                color:#dc2626;
                text-align:center;
            ">
                ${esc(e.message)}
            </p>
        `;
    }
}

/* ---------- DOCUMENT LIST ---------- */

function docList(docs) {

    if (!Array.isArray(docs) || docs.length === 0) {
        return `
            <p class="muted">
                No documents uploaded yet.
            </p>
        `;
    }

    return docs.map(d => {

        const id = d.id ?? d.Id;
        const fileName = d.fileName ?? d.FileName;
        const documentType = d.documentType ?? d.DocumentType;

        return `
            <div style="
                margin:8px 0;
                padding:10px;
                display:flex;
                justify-content:space-between;
                align-items:center;
                gap:10px;
                border:1px solid #e5e7eb;
                border-radius:8px;
            ">

                <div>
                    <strong>${esc(documentType)}</strong>
                    <br>
                    <small>${esc(fileName)}</small>
                </div>

                <button
                    type="button"
                    class="docview"
                    data-id="${esc(id)}"
                    data-name="${esc(fileName)}">
                    View document
                </button>

            </div>
        `;
    }).join('');
}

/* ---------- CUSTOMER HOME ---------- */

async function home() {

    const a = await api('/applications');

    $('#view').innerHTML =
        title(
            'Welcome back, ' + esc(user.fullName),
            'Your banking journey at a glance.'
        ) +

        `
        <div class="grid">

            <div class="card">
                TOTAL APPLICATIONS
                <h2>${a.length}</h2>
            </div>

            <div class="card">
                IN REVIEW
                <h2>${a.filter(x => x.status === 'Under Review').length}</h2>
            </div>

            <div class="card">
                COMPLETED
                <h2>${a.filter(x =>
                    ['Approved', 'Rejected'].includes(x.status)
                ).length}</h2>
            </div>

        </div>

        <div class="card">
            <h3>One clear next step</h3>

            <p>
                Choose a product, submit an application,
                and upload requested KYC documents.
            </p>

            <button class="primary"
                    onclick="view('products')">
                Explore products
            </button>
        </div>
        `;
}

/* ---------- PRODUCTS ---------- */

async function products() {

    const p = await api('/products');

    $('#view').innerHTML =
        title(
            'Choose a banking product',
            'Start a trackable application.'
        ) +

        `
        <div class="grid">
            ${p.map(x => `
                <div class="card">

                    <span class="pill">
                        ${esc(x.category)}
                    </span>

                    <h3>${esc(x.name)}</h3>

                    <p>${esc(x.description)}</p>

                    <p><b>${esc(x.rate)}</b></p>

                    <p>Documents: ${esc(x.docs)}</p>

                    <button class="primary"
                        onclick="apply(${x.id},'${esc(x.name)}')">
                        Apply now
                    </button>

                </div>
            `).join('')}
        </div>
        `;
}

async function apply(id, n) {

    const notes = prompt('Optional note for reviewer:', '');

    try {
        await api('/applications', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({
                productId: id,
                notes
            })
        });

        msg(n + ' application submitted.');

        view('apps');

    } catch (e) {
        msg(e.message, true);
    }
}

/* =====================================================
   CUSTOMER APPLICATIONS AND KYC UPLOADS
===================================================== */

async function apps() {

    const a = await api('/applications');

    $('#view').innerHTML =
        title(
            'My applications',
            'Upload KYC documents and track progress.'
        ) +

        (
            a.length
                ? `
                    <div class="grid">

                        ${a.map(x => `
                            <div class="card">

                                <div class="row">

                                    <span class="pill">
                                        ${esc(x.status)}
                                    </span>

                                    <small>#${x.id}</small>

                                </div>

                                <h3>${esc(x.product)}</h3>

                                <p>
                                    Submitted:
                                    ${new Date(x.createdAt).toLocaleDateString()}
                                </p>

                                <h4>Uploaded KYC Documents</h4>

                                <p>
                                    ${Array.isArray(x.documents)
                                        ? x.documents.length
                                        : 0
                                    } documents uploaded
                                </p>

                                ${docList(x.documents)}

                                <form onsubmit="upload(event,${x.id})">

                                    <label>Document type</label>

                                    <select name="documentType" required>
                                        <option>Identity proof</option>
                                        <option>Address proof</option>
                                        <option>Income proof</option>
                                        <option>Other</option>
                                    </select>

                                    <label>PDF/JPG/PNG</label>

                                    <input
                                        name="file"
                                        type="file"
                                        accept=".pdf,.jpg,.jpeg,.png"
                                        required
                                    >

                                    <button class="primary">
                                        Upload securely
                                    </button>

                                </form>

                            </div>
                        `).join('')}

                    </div>
                `
                : `
                    <div class="card">
                        No applications yet.
                        Explore products to get started.
                    </div>
                `
        );
}

/* ---------- UPLOAD DOCUMENT ---------- */

async function upload(e, id) {

    e.preventDefault();

    const form = e.target;
    const f = form.file.files[0];

    if (!f) {
        msg('Please select a document.', true);
        return;
    }

    const d = new FormData();

    d.append('file', f);

    try {

        await api(
            `/applications/${id}/documents?documentType=${
                encodeURIComponent(form.documentType.value)
            }`,
            {
                method: 'POST',
                body: d
            }
        );

        msg('Document uploaded successfully.');

        await apps();

    } catch (x) {
        msg(x.message, true);
    }
}

/* ---------- NOTIFICATIONS ---------- */

async function notes() {

    const n = await api('/notifications');

    $('#view').innerHTML =
        title(
            'Notifications',
            'Application events and updates.'
        ) +

        (
            n.length
                ? n.map(x => `
                    <div class="notice">
                        ${esc(x.message)}

                        <br>

                        <small>
                            ${new Date(x.createdAt).toLocaleString()}
                        </small>
                    </div>
                `).join('')
                : `
                    <div class="card">
                        You are all caught up.
                    </div>
                `
        );
}

/* =====================================================
   AGENT DASHBOARD
===================================================== */

async function agent() {

    if (user.role !== 'Agent') {

        $('#view').innerHTML =
            title(
                'Agent desk',
                'Support agent workspace'
            ) +

            `
            <div class="notice">
                Sign out and use
                agent@fintrust.demo / Demo@12345.
            </div>
            `;

        return;
    }

    const ts = await api('/tickets');
    const applications = await api('/applications');

    const statuses = [
        'Under Review',
        'More Information Required',
        'Approved',
        'Rejected'
    ];

    $('#view').innerHTML =
        title(
            'Agent intelligence desk',
            'Explainable AI assistance with human review.'
        ) +

        `
        <h3>Application review queue</h3>

        <div class="grid">

            ${
                applications.map(a => `
                    <div class="card">

                        <span class="pill">
                            ${esc(a.status)}
                        </span>

                        <h3>
                            ${esc(a.product)} · #${a.id}
                        </h3>

                        <h4>Customer KYC Documents</h4>

                        <p>
                            ${
                                Array.isArray(a.documents)
                                    ? a.documents.length
                                    : 0
                            } KYC document(s)
                        </p>

                        ${docList(a.documents)}

                        <label>Update application status</label>

                        <select id="status-${a.id}">
                            ${
                                statuses.map(s => `
                                    <option ${
                                        s === a.status ? 'selected' : ''
                                    }>
                                        ${s}
                                    </option>
                                `).join('')
                            }
                        </select>

                        <button
                            class="primary"
                            onclick="changeStatus(${a.id})">
                            Update status & notify
                        </button>

                    </div>
                `).join('') ||

                '<p class="muted">No customer applications yet.</p>'
            }

        </div>

        <h3>Customer support tickets</h3>

        <div class="two">

            <div>
                ${
                    ts.map(t => `
                        <div
                            class="card ticket ${
                                chosen === t.id ? 'sel' : ''
                            }"
                            onclick="selectTicket(${t.id})">

                            <span class="pill">
                                ${esc(t.status)}
                            </span>

                            <h3>${esc(t.subject)}</h3>

                            <p>${esc(t.customerName)}</p>

                            <p>
                                ${esc(t.message.slice(0, 95))}…
                            </p>

                        </div>
                    `).join('')
                }
            </div>

            <div id="detail" class="card">

                <h3>Select a ticket</h3>

                <p>
                    Generate an AI brief and next-best actions.
                </p>

            </div>

        </div>
        `;

    if (chosen) {
        selectTicket(chosen);
    }
}

/* ---------- UPDATE APPLICATION STATUS ---------- */

async function changeStatus(id) {

    try {

        const status = $('#status-' + id).value;

        await api(`/applications/${id}/status`, {
            method: 'PATCH',
            headers: {
                'Content-Type': 'application/json'
            },
            body: JSON.stringify({ status })
        });

        msg(
            'Application status updated and customer notification created.'
        );

        await agent();

    } catch (e) {
        msg(e.message, true);
    }
}

/* ---------- SELECT TICKET ---------- */

async function selectTicket(id) {

    chosen = id;

    const ts = await api('/tickets');

    const t = ts.find(x => x.id === id);

    if (!t) {
        msg('Ticket not found.', true);
        return;
    }

    $('#detail').innerHTML = `
        <h3>${esc(t.subject)}</h3>

        <p>${esc(t.customerName)}</p>

        <p>${esc(t.message)}</p>

        <button class="primary"
                onclick="assist(${id})">
            ✦ Generate AI assistance
        </button>

        <div id="result"></div>
    `;
}

/* ---------- AI ASSISTANCE ---------- */

async function assist(id) {

    $('#result').innerHTML = '<p>Analyzing...</p>';

    try {

        const r = await api(`/tickets/${id}/assist`, {
            method: 'POST'
        });

        $('#result').innerHTML = `

            <div class="notice">

                <b>Summary</b>

                <p>${esc(r.summary)}</p>

                <b>Sentiment: ${esc(r.sentiment)}</b>

            </div>

            <h3>Suggested response</h3>

            <textarea id="reply">${esc(r.suggestedResponse)}</textarea>

            <button class="primary"
                    onclick="reply(${id})">
                Save agent response
            </button>

            <h3>Next-best actions</h3>

            ${
                r.nextBestActions.map(a => `
                    <div class="action">

                        <div class="row">

                            <b>${esc(a.action)}</b>

                            <span class="pill">
                                ${esc(a.priority)}
                            </span>

                        </div>

                        <p>${esc(a.reason)}</p>

                    </div>
                `).join('')
            }

            <small>${esc(r.disclaimer)}</small>
        `;

    } catch (e) {
        $('#result').innerHTML = esc(e.message);
    }
}

/* ---------- SAVE AGENT RESPONSE ---------- */

async function reply(id) {

    try {

        await api(`/tickets/${id}/reply`, {
            method: 'POST',
            headers: {
                'Content-Type': 'application/json'
            },
            body: JSON.stringify({
                message: $('#reply').value
            })
        });

        msg('Agent response saved to demo ticket.');

        await agent();

    } catch (e) {
        msg(e.message, true);
    }
}

/* ---------- START APPLICATION ---------- */

authState();
