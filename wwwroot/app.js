const $ = (selector) => document.querySelector(selector);
const form = $('#scan-form');
const submitButton = $('#submit-button');
const cancelButton = $('#cancel-button');
const activity = $('#activity');
let scanId = null;
let pollTimer = null;

async function api(url, options = {}) {
  const response = await fetch(url, { headers: { 'Content-Type': 'application/json', ...(options.headers || {}) }, ...options });
  const body = response.status === 204 ? null : await response.json().catch(() => null);
  if (!response.ok) throw new Error(body?.message || `Falha local: HTTP ${response.status}.`);
  return body;
}

async function loadDefaults() {
  try {
    const data = await api('/api/defaults');
    $('#start-date').value = data.startDate;
    $('#end-date').value = data.endDate;
    $('#output-directory').value = data.outputDirectory;
  } catch (error) { showNotice(error.message, 'failed'); }
}

function validListInputs() {
  return $('#cnpj').value.trim() && $('#start-date').value && $('#end-date').value && $('#output-directory').value.trim();
}

async function refreshDocuments() {
  if (!validListInputs()) return;
  try {
    const params = new URLSearchParams({
      cnpj: $('#cnpj').value.trim(),
      startDate: $('#start-date').value,
      endDate: $('#end-date').value,
      outputDirectory: $('#output-directory').value.trim(),
      environment: $('#environment').value,
    });
    const docs = await api(`/api/documents?${params}`);
    renderDocuments(docs);
  } catch (error) {
    $('#results-meta').textContent = error.message;
  }
}

function renderDocuments(docs) {
  const container = $('#results');
  container.replaceChildren();
  $('#results-meta').textContent = `${docs.length} XML${docs.length === 1 ? '' : 's'} salvo${docs.length === 1 ? '' : 's'} no período selecionado.`;
  if (!docs.length) {
    const empty = document.createElement('div');
    empty.className = 'empty-state';
    empty.innerHTML = '<span>XML</span><p>Nenhum XML emitido encontrado neste período.</p>';
    container.append(empty);
    return;
  }
  for (const doc of docs) {
    const row = document.createElement('div');
    row.className = 'document-row';
    const date = document.createElement('span');
    date.className = 'doc-date';
    date.textContent = new Intl.DateTimeFormat('pt-BR', { timeZone: 'UTC' }).format(new Date(`${doc.issueDate}T12:00:00Z`));
    const key = document.createElement('span');
    key.className = 'doc-key';
    key.textContent = doc.accessKey;
    const open = document.createElement('button');
    open.className = 'doc-open';
    open.type = 'button';
    open.textContent = 'Abrir XML';
    const params = new URLSearchParams({ cnpj: doc.emitterCnpj, date: doc.issueDate, key: doc.accessKey, outputDirectory: $('#output-directory').value.trim(), environment: $('#environment').value });
    open.addEventListener('click', () => window.open(`/api/xml?${params}`, '_blank', 'noopener'));
    row.append(date, key, open);
    container.append(row);
  }
}

function showNotice(message, state = 'failed') {
  activity.classList.remove('hidden');
  $('#activity-title').textContent = state === 'completed' ? 'Consulta concluída' : state === 'cancelled' ? 'Consulta cancelada' : 'Atenção';
  $('#activity-message').textContent = message;
  $('#status-pill').textContent = state === 'completed' ? 'Concluída' : state === 'cancelled' ? 'Cancelada' : 'Verifique';
  $('#status-pill').className = `status-pill ${state}`;
  $('.progress-bar').style.animation = 'none';
  $('.progress-bar').style.width = state === 'completed' ? '100%' : '0%';
}

function updateScan(snapshot) {
  activity.classList.remove('hidden');
  $('#activity-message').textContent = snapshot.message;
  $('#last-nsu').textContent = snapshot.lastNsu.toLocaleString('pt-BR');
  $('#processed-count').textContent = snapshot.processedDocuments.toLocaleString('pt-BR');
  $('#saved-count').textContent = snapshot.savedDocuments.toLocaleString('pt-BR');
  $('#authorization').textContent = snapshot.authorization || '';
  const running = snapshot.state === 'running' || snapshot.state === 'starting';
  submitButton.disabled = running;
  cancelButton.classList.toggle('hidden', !running);
  $('#status-pill').textContent = ({ starting: 'Iniciando', running: 'Consultando', completed: 'Concluída', cancelled: 'Cancelada', paused: 'Pausada', failed: 'Falhou' })[snapshot.state] || snapshot.state;
  $('#status-pill').className = `status-pill ${snapshot.state}`;
  $('#activity-title').textContent = running ? 'Consulta em andamento' : snapshot.state === 'completed' ? 'Consulta concluída' : 'Consulta encerrada';
  $('.progress-bar').style.animation = running ? '' : 'none';
  if (!running) $('.progress-bar').style.width = snapshot.state === 'completed' ? '100%' : '0%';
  if (snapshot.results) renderDocuments(snapshot.results);
  if (snapshot.state === 'paused') submitButton.disabled = false;
  if (!running) {
    scanId = null;
    cancelButton.classList.add('hidden');
    if (pollTimer) clearTimeout(pollTimer);
  }
}

async function pollScan(id) {
  try {
    const snapshot = await api(`/api/scans/${id}`);
    updateScan(snapshot);
    if (snapshot.state === 'running' || snapshot.state === 'starting') pollTimer = setTimeout(() => pollScan(id), 1000);
    else await refreshDocuments();
  } catch (error) {
    showNotice(error.message);
    submitButton.disabled = false;
    cancelButton.classList.add('hidden');
  }
}

form.addEventListener('submit', async (event) => {
  event.preventDefault();
  if (!form.reportValidity()) return;
  const file = $('#certificate').files[0];
  if (!file) return showNotice('Selecione o arquivo A1 do contador.');
  if (!/\.(pfx|p12)$/i.test(file.name)) return showNotice('O certificado precisa estar em .pfx ou .p12.');
  if ($('#end-date').value < $('#start-date').value) return showNotice('A data final deve ser igual ou posterior à data inicial.');

  submitButton.disabled = true;
  activity.classList.remove('hidden');
  $('#activity-title').textContent = 'Preparando consulta';
  $('#activity-message').textContent = 'O certificado será usado somente durante esta execução.';
  $('#status-pill').textContent = 'Iniciando';
  $('#status-pill').className = 'status-pill';

  const bytes = new Uint8Array(await file.arrayBuffer());
  let binary = '';
  for (let offset = 0; offset < bytes.length; offset += 0x8000) binary += String.fromCharCode(...bytes.subarray(offset, offset + 0x8000));
  let certificateBase64 = btoa(binary);
  bytes.fill(0);

  try {
    const scan = await api('/api/scans', {
      method: 'POST',
      body: JSON.stringify({
        cnpj: $('#cnpj').value.trim(),
        startDate: $('#start-date').value,
        endDate: $('#end-date').value,
        outputDirectory: $('#output-directory').value.trim(),
        environment: $('#environment').value,
        certificateFileName: file.name,
        certificateBase64,
        certificatePassword: $('#certificate-password').value,
      }),
    });
    certificateBase64 = '';
    $('#certificate-password').value = '';
    $('#certificate').value = '';
    scanId = scan.id;
    updateScan(scan);
    pollScan(scanId);
  } catch (error) {
    certificateBase64 = '';
    $('#certificate-password').value = '';
    $('#certificate').value = '';
    showNotice(error.message);
    submitButton.disabled = false;
  }
});

cancelButton.addEventListener('click', async () => {
  if (!scanId) return;
  try { await api(`/api/scans/${scanId}`, { method: 'DELETE' }); }
  catch (error) { showNotice(error.message); }
});

$('#toggle-password').addEventListener('click', () => {
  const input = $('#certificate-password');
  input.type = input.type === 'password' ? 'text' : 'password';
  $('#toggle-password').textContent = input.type === 'password' ? 'Mostrar' : 'Ocultar';
});

$('#open-folder').addEventListener('click', async () => {
  if (!$('#output-directory').value.trim()) return;
  try { await api('/api/open-folder', { method: 'POST', body: JSON.stringify({ path: $('#output-directory').value.trim() }) }); }
  catch (error) { showNotice(error.message); }
});

$('#open-logs').addEventListener('click', async () => {
  if (!$('#output-directory').value.trim()) return showNotice('Informe a pasta de saída para localizar os logs.');
  try { await api('/api/open-logs', { method: 'POST', body: JSON.stringify({ path: $('#output-directory').value.trim() }) }); }
  catch (error) { showNotice(error.message); }
});

for (const field of ['#cnpj', '#start-date', '#end-date', '#output-directory', '#environment'])
  $(field).addEventListener('change', refreshDocuments);

loadDefaults();
