const state = {
  items: [],
  pendingFiles: [],
  isSearchMode: false,
  searchMatches: [],
  sort: localStorage.getItem('dumpbox-sort') || 'created_desc',
  view: localStorage.getItem('dumpbox-view') || 'list',
  editingItemId: null,
  settings: null,
  authEnabled: false,
  toastTimer: null,
  pollTimer: null
};

const els = {
  itemCountPill: document.getElementById('item-count-pill'),
  themeToggle: document.getElementById('theme-toggle'),
  sunIcon: document.getElementById('theme-icon-sun'),
  moonIcon: document.getElementById('theme-icon-moon'),
  settingsBtn: document.getElementById('settings-btn'),
  aiStatusDot: document.getElementById('ai-status-dot'),
  setupBanner: document.getElementById('setup-banner'),
  bannerSettingsBtn: document.getElementById('banner-settings-btn'),

  searchForm: document.getElementById('search-form'),
  searchInput: document.getElementById('search-input'),
  searchClearBtn: document.getElementById('search-clear-btn'),
  searchSubmitBtn: document.getElementById('search-submit-btn'),

  answerPanel: document.getElementById('answer-panel'),
  answerModeLabel: document.getElementById('answer-mode-label'),
  answerWarning: document.getElementById('answer-warning'),
  answerBody: document.getElementById('answer-body'),
  answerCloseBtn: document.getElementById('answer-close-btn'),

  captureCard: document.getElementById('capture-card'),
  captureForm: document.getElementById('capture-form'),
  captureInput: document.getElementById('capture-input'),
  pendingAttachments: document.getElementById('pending-attachments'),
  fileInput: document.getElementById('file-input'),
  attachBtn: document.getElementById('attach-btn'),
  saveBtn: document.getElementById('save-btn'),

  feedTitle: document.getElementById('feed-title'),
  feedMeta: document.getElementById('feed-meta'),
  sortSelect: document.getElementById('sort-select'),
  viewSelect: document.getElementById('view-select'),
  itemsContainer: document.getElementById('items-container'),
  emptyState: document.getElementById('empty-state'),

  editModal: document.getElementById('edit-modal'),
  editCloseBtn: document.getElementById('edit-close-btn'),
  editCancelBtn: document.getElementById('edit-cancel-btn'),
  editForm: document.getElementById('edit-form'),
  editTextarea: document.getElementById('edit-textarea'),
  editSaveBtn: document.getElementById('edit-save-btn'),

  settingsModal: document.getElementById('settings-modal'),
  settingsCloseBtn: document.getElementById('settings-close-btn'),
  apiKeyInput: document.getElementById('api-key-input'),
  keyStatusText: document.getElementById('key-status-text'),
  chatModelInput: document.getElementById('chat-model-input'),
  embeddingModelInput: document.getElementById('embedding-model-input'),
  statTotal: document.getElementById('stat-total'),
  statEmbedded: document.getElementById('stat-embedded'),
  statPending: document.getElementById('stat-pending'),
  statFailed: document.getElementById('stat-failed'),
  statAttachments: document.getElementById('stat-attachments'),
  settingsFeedback: document.getElementById('settings-feedback'),
  testKeyBtn: document.getElementById('test-key-btn'),
  reindexBtn: document.getElementById('reindex-btn'),
  clearKeyBtn: document.getElementById('clear-key-btn'),
  logoutBtn: document.getElementById('logout-btn'),
  saveSettingsBtn: document.getElementById('save-settings-btn'),

  loginScreen: document.getElementById('login-screen'),
  loginForm: document.getElementById('login-form'),
  loginPassword: document.getElementById('login-password'),
  loginError: document.getElementById('login-error'),
  loginSubmitBtn: document.getElementById('login-submit-btn'),

  lightbox: document.getElementById('lightbox'),
  lightboxImg: document.getElementById('lightbox-img'),
  lightboxCaption: document.getElementById('lightbox-caption'),
  lightboxClose: document.getElementById('lightbox-close'),
  toast: document.getElementById('toast')
};

// ─── Initialization ─────────────────────────────────────────────────────────

initTheme();
els.sortSelect.value = state.sort;
els.viewSelect.value = state.view;
applyViewClass();
bindEvents();
registerServiceWorker();
handleShareTargetParams();
bootstrapApp();

async function bootstrapApp() {
  try {
    const res = await fetch('/api/auth/status');
    const auth = await res.json();
    state.authEnabled = Boolean(auth.authEnabled);
    els.logoutBtn.classList.toggle('hidden', !state.authEnabled);

    if (auth.authEnabled && !auth.authenticated) {
      showLoginScreen();
      return;
    }
    hideLoginScreen();
    await Promise.all([loadSettings(), loadItems()]);
  } catch (err) {
    console.error('Bootstrap failed:', err);
    showToast('Could not connect to server.');
  }
}

function showLoginScreen() {
  els.loginError.classList.add('hidden');
  els.loginPassword.value = '';
  els.loginScreen.classList.remove('hidden');
  setTimeout(() => els.loginPassword.focus(), 60);
}

function hideLoginScreen() {
  els.loginScreen.classList.add('hidden');
}

async function handleLogin(e) {
  e.preventDefault();
  const password = els.loginPassword.value;
  els.loginSubmitBtn.disabled = true;
  els.loginError.classList.add('hidden');

  try {
    const res = await fetch('/api/auth/login', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ password })
    });
    const data = await res.json();
    if (!res.ok) {
      els.loginError.textContent = data.error || 'Incorrect password or PIN.';
      els.loginError.classList.remove('hidden');
      els.loginPassword.select();
      return;
    }
    hideLoginScreen();
    await Promise.all([loadSettings(), loadItems()]);
  } catch (err) {
    els.loginError.textContent = 'Login failed. Please try again.';
    els.loginError.classList.remove('hidden');
  } finally {
    els.loginSubmitBtn.disabled = false;
  }
}

async function handleLogout() {
  try {
    await fetch('/api/auth/logout', { method: 'POST' });
    closeSettings();
    showLoginScreen();
    showToast('Signed out');
  } catch (err) {
    showToast('Could not sign out');
  }
}

function registerServiceWorker() {
  if ('serviceWorker' in navigator) {
    navigator.serviceWorker.register('/sw.js').catch((err) => {
      console.warn('SW registration skipped:', err);
    });
  }
}

function handleShareTargetParams() {
  const params = new URLSearchParams(window.location.search);
  const title = params.get('title') || '';
  const text = params.get('text') || '';
  const url = params.get('url') || '';
  const parts = [title, text, url].map((p) => p.trim()).filter(Boolean);
  if (parts.length > 0) {
    els.captureInput.value = parts.join('\n');
    autoResizeTextarea();
    window.history.replaceState({}, document.title, window.location.pathname);
    showToast('Shared item ready — tap Save to Inbox');
    els.captureInput.focus();
  }
}

function initTheme() {
  const saved = localStorage.getItem('dumpbox-theme');
  const prefersDark = window.matchMedia('(prefers-color-scheme: dark)').matches;
  const theme = saved || (prefersDark ? 'dark' : 'light');
  applyTheme(theme);
}

function applyTheme(theme) {
  document.documentElement.setAttribute('data-theme', theme);
  localStorage.setItem('dumpbox-theme', theme);
  els.sunIcon.classList.toggle('hidden', theme === 'dark');
  els.moonIcon.classList.toggle('hidden', theme !== 'dark');
}

function applyViewClass() {
  els.itemsContainer.className = `items-container view-${state.view}`;
}

function bindEvents() {
  els.themeToggle.addEventListener('click', () => {
    const current = document.documentElement.getAttribute('data-theme');
    applyTheme(current === 'dark' ? 'light' : 'dark');
  });

  els.sortSelect.addEventListener('change', () => {
    state.sort = els.sortSelect.value;
    localStorage.setItem('dumpbox-sort', state.sort);
    if (state.isSearchMode) {
      renderGroupedItems(state.searchMatches, true);
    } else {
      loadItems();
    }
  });

  els.viewSelect.addEventListener('change', () => {
    state.view = els.viewSelect.value;
    localStorage.setItem('dumpbox-view', state.view);
    applyViewClass();
  });

  els.settingsBtn.addEventListener('click', openSettings);
  els.bannerSettingsBtn.addEventListener('click', openSettings);
  els.settingsCloseBtn.addEventListener('click', closeSettings);
  els.settingsModal.addEventListener('click', (e) => {
    if (e.target === els.settingsModal) closeSettings();
  });

  els.editCloseBtn.addEventListener('click', closeEditModal);
  els.editCancelBtn.addEventListener('click', closeEditModal);
  els.editModal.addEventListener('click', (e) => {
    if (e.target === els.editModal) closeEditModal();
  });
  els.editForm.addEventListener('submit', saveEditedItem);

  els.saveSettingsBtn.addEventListener('click', saveSettings);
  els.testKeyBtn.addEventListener('click', testConnection);
  els.reindexBtn.addEventListener('click', reindexItems);
  els.clearKeyBtn.addEventListener('click', removeApiKey);
  els.logoutBtn.addEventListener('click', handleLogout);
  els.loginForm.addEventListener('submit', handleLogin);

  // Search
  els.searchForm.addEventListener('submit', runSmartSearch);
  els.searchInput.addEventListener('input', () => {
    els.searchClearBtn.classList.toggle('hidden', !els.searchInput.value.trim());
  });
  els.searchClearBtn.addEventListener('click', clearSearch);
  els.answerCloseBtn.addEventListener('click', clearSearch);

  // Capture
  els.captureForm.addEventListener('submit', saveNewItem);
  els.captureInput.addEventListener('input', autoResizeTextarea);
  els.captureInput.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key === 'Enter') {
      e.preventDefault();
      saveNewItem(e);
    }
  });
  els.captureInput.addEventListener('paste', handlePaste);

  els.attachBtn.addEventListener('click', () => els.fileInput.click());
  els.fileInput.addEventListener('change', () => {
    addPendingFiles(els.fileInput.files);
    els.fileInput.value = '';
  });

  ['dragenter', 'dragover'].forEach((evt) => {
    els.captureCard.addEventListener(evt, (e) => {
      e.preventDefault();
      els.captureCard.classList.add('drag-over');
    });
  });
  ['dragleave', 'drop'].forEach((evt) => {
    els.captureCard.addEventListener(evt, (e) => {
      e.preventDefault();
      els.captureCard.classList.remove('drag-over');
    });
  });
  els.captureCard.addEventListener('drop', (e) => {
    if (e.dataTransfer && e.dataTransfer.files.length > 0) {
      addPendingFiles(e.dataTransfer.files);
    }
  });

  // Lightbox & Escape
  els.lightboxClose.addEventListener('click', closeLightbox);
  els.lightbox.addEventListener('click', (e) => {
    if (e.target === els.lightbox) closeLightbox();
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') {
      closeLightbox();
      closeSettings();
      closeEditModal();
    }
  });
}

// ─── API Calls ──────────────────────────────────────────────────────────────

async function loadSettings() {
  try {
    const res = await fetch('/api/settings');
    if (!res.ok) return;
    const data = await res.json();
    state.settings = data;
    updateSettingsUI(data);
  } catch (err) {
    console.error(err);
  }
}

function updateSettingsUI(data) {
  els.aiStatusDot.classList.toggle('online', data.hasKey);
  els.aiStatusDot.classList.toggle('offline', !data.hasKey);
  els.setupBanner.classList.toggle('hidden', data.hasKey);
  els.itemCountPill.textContent = `${data.totalItems} saved`;

  els.chatModelInput.value = data.chatModel || 'gemini-3.5-flash-lite';
  els.embeddingModelInput.value = data.embeddingModel || 'gemini-embedding-001';
  els.statTotal.textContent = data.totalItems;
  els.statEmbedded.textContent = data.embeddedItems;
  els.statPending.textContent = data.pendingItems ?? 0;
  els.statFailed.textContent = data.failedItems ?? 0;
  els.statAttachments.textContent = data.totalAttachments;
  els.clearKeyBtn.classList.toggle('hidden', data.keySource !== 'database');

  if (data.hasKey) {
    const sourceLabel = data.keySource === 'env' ? 'environment variable' : data.keySource === 'config' ? 'config file' : 'local database';
    els.keyStatusText.textContent = `Connected (${data.maskedKey} via ${sourceLabel})`;
  } else {
    els.keyStatusText.textContent = 'Not configured yet.';
  }
}

async function loadItems(silent = false) {
  try {
    const res = await fetch(`/api/items?sort=${encodeURIComponent(state.sort)}`);
    if (!res.ok) throw new Error('Failed to load items');
    state.items = await res.json();
    if (!state.isSearchMode) {
      els.feedTitle.textContent = 'Everything Saved';
      els.feedMeta.textContent = state.items.length === 1 ? '1 item' : `${state.items.length} items`;
      els.itemCountPill.textContent = `${state.items.length} saved`;
      renderGroupedItems(state.items, false);
    }
    schedulePendingPoll();
  } catch (err) {
    if (!silent) showToast('Could not load saved items.');
    console.error(err);
  }
}

function schedulePendingPoll() {
  clearTimeout(state.pollTimer);
  const hasActivePending =
    state.settings?.hasKey &&
    state.items.some((i) => i.status === 'pending' && i.statusError !== 'No Gemini API key configured yet.');

  if (hasActivePending) {
    state.pollTimer = setTimeout(async () => {
      await loadItems(true);
      await loadSettings();
    }, 2500);
  }
}

async function saveNewItem(e) {
  e.preventDefault();
  const content = els.captureInput.value.trim();
  if (!content && state.pendingFiles.length === 0) {
    els.captureInput.focus();
    return;
  }

  const formData = new FormData();
  formData.append('content', content);
  for (const file of state.pendingFiles) {
    formData.append('files', file, file.name);
  }

  els.saveBtn.disabled = true;
  els.saveBtn.textContent = 'Saving...';

  try {
    const res = await fetch('/api/items', { method: 'POST', body: formData });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || 'Could not save item.');

    els.captureInput.value = '';
    els.captureInput.style.height = 'auto';
    state.pendingFiles = [];
    renderPendingAttachments();

    if (state.isSearchMode) {
      clearSearch();
    } else {
      await loadItems(true);
    }

    showToast(state.settings?.hasKey ? 'Saved! Indexing in background...' : 'Saved to your inbox');
    loadSettings();
  } catch (err) {
    showToast(err.message || 'Save failed');
  } finally {
    els.saveBtn.disabled = false;
    els.saveBtn.textContent = 'Save to Inbox';
  }
}

async function togglePin(item) {
  try {
    const res = await fetch(`/api/items/${item.id}`, {
      method: 'PATCH',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ isPinned: !item.isPinned })
    });
    if (!res.ok) throw new Error('Could not update pin state');
    const updated = await res.json();

    const idx = state.items.findIndex((i) => i.id === updated.id);
    if (idx !== -1) state.items[idx] = updated;
    if (state.isSearchMode) {
      const sIdx = state.searchMatches.findIndex((i) => i.id === updated.id);
      if (sIdx !== -1) state.searchMatches[sIdx] = updated;
      renderGroupedItems(state.searchMatches, true);
    } else {
      await loadItems(true);
    }
    showToast(updated.isPinned ? 'Pinned to top' : 'Unpinned');
  } catch (err) {
    showToast(err.message || 'Pin failed');
  }
}

function openEditModal(item) {
  state.editingItemId = item.id;
  els.editTextarea.value = item.content || '';
  els.editModal.classList.remove('hidden');
  setTimeout(() => els.editTextarea.focus(), 40);
}

function closeEditModal() {
  state.editingItemId = null;
  els.editModal.classList.add('hidden');
}

async function saveEditedItem(e) {
  e.preventDefault();
  if (!state.editingItemId) return;

  const content = els.editTextarea.value.trim();
  els.editSaveBtn.disabled = true;
  els.editSaveBtn.textContent = 'Saving...';

  try {
    const res = await fetch(`/api/items/${state.editingItemId}`, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ content })
    });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || 'Could not save changes');

    closeEditModal();
    if (state.isSearchMode) {
      const sIdx = state.searchMatches.findIndex((i) => i.id === data.id);
      if (sIdx !== -1) state.searchMatches[sIdx] = data;
      renderGroupedItems(state.searchMatches, true);
    } else {
      await loadItems(true);
    }
    loadSettings();
    showToast(state.settings?.hasKey ? 'Updated! Re-indexing...' : 'Note updated');
  } catch (err) {
    showToast(err.message || 'Update failed');
  } finally {
    els.editSaveBtn.disabled = false;
    els.editSaveBtn.textContent = 'Save Changes';
  }
}

async function retryItem(id) {
  try {
    const res = await fetch(`/api/items/${id}/retry`, { method: 'POST' });
    const data = await res.json();
    if (!res.ok) {
      showToast(data.error || 'Could not retry indexing');
      return;
    }
    showToast('Retry queued...');
    await loadItems(true);
    loadSettings();
  } catch (err) {
    showToast('Retry failed');
  }
}

async function deleteItem(id) {
  try {
    const res = await fetch(`/api/items/${id}`, { method: 'DELETE' });
    if (!res.ok) throw new Error('Delete failed');
    state.items = state.items.filter((i) => i.id !== id);
    state.searchMatches = state.searchMatches.filter((i) => i.id !== id);

    if (state.isSearchMode) {
      renderGroupedItems(state.searchMatches, true);
    } else {
      renderGroupedItems(state.items, false);
    }
    els.itemCountPill.textContent = `${state.items.length} saved`;
    els.feedMeta.textContent = state.isSearchMode
      ? `${state.searchMatches.length} sources found`
      : `${state.items.length} items`;
    showToast('Deleted item and files');
    loadSettings();
  } catch (err) {
    showToast('Could not delete item');
  }
}

async function runSmartSearch(e) {
  e.preventDefault();
  const query = els.searchInput.value.trim();
  if (!query) {
    clearSearch();
    return;
  }

  els.searchSubmitBtn.disabled = true;
  els.searchSubmitBtn.textContent = 'Asking...';
  els.searchClearBtn.classList.remove('hidden');

  els.answerPanel.classList.remove('hidden');
  els.answerModeLabel.textContent = 'Thinking...';
  els.answerWarning.classList.add('hidden');
  els.answerBody.innerHTML = '<p>Searching your saved notes, links, images, and files...</p>';

  try {
    const res = await fetch('/api/search', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ query })
    });
    const data = await res.json();
    if (!res.ok) throw new Error(data.error || 'Search failed');

    state.isSearchMode = true;
    state.searchMatches = data.items || [];
    els.answerModeLabel.textContent = data.mode === 'gemini' ? 'Gemini Answer' : 'Local Keyword Match';
    els.answerBody.innerHTML = renderSafeMarkdown(data.answer || 'No answer returned.');

    if (data.warning) {
      els.answerWarning.textContent = data.warning;
      els.answerWarning.classList.remove('hidden');
    } else {
      els.answerWarning.classList.add('hidden');
    }

    els.feedTitle.textContent = 'Matching Items';
    els.feedMeta.textContent = state.searchMatches.length === 1 ? '1 source found' : `${state.searchMatches.length} sources found`;
    renderGroupedItems(state.searchMatches, true);
  } catch (err) {
    els.answerModeLabel.textContent = 'Error';
    els.answerBody.textContent = err.message || 'Search failed.';
  } finally {
    els.searchSubmitBtn.disabled = false;
    els.searchSubmitBtn.textContent = 'Ask';
  }
}

function clearSearch() {
  els.searchInput.value = '';
  els.searchClearBtn.classList.add('hidden');
  els.answerPanel.classList.add('hidden');
  state.isSearchMode = false;
  state.searchMatches = [];
  loadItems(true);
}

// ─── Settings Modal ─────────────────────────────────────────────────────────

function openSettings() {
  els.settingsFeedback.classList.add('hidden');
  els.apiKeyInput.value = '';
  loadSettings();
  els.settingsModal.classList.remove('hidden');
}

function closeSettings() {
  els.settingsModal.classList.add('hidden');
}

function showSettingsFeedback(message, isOk) {
  els.settingsFeedback.textContent = message;
  els.settingsFeedback.className = `settings-feedback ${isOk ? 'ok' : 'err'}`;
}

async function saveSettings() {
  els.saveSettingsBtn.disabled = true;
  try {
    const payload = {
      chatModel: els.chatModelInput.value.trim(),
      embeddingModel: els.embeddingModelInput.value.trim()
    };
    const keyVal = els.apiKeyInput.value.trim();
    if (keyVal) payload.apiKey = keyVal;

    const res = await fetch('/api/settings', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    });
    const data = await res.json();
    state.settings = data;
    updateSettingsUI(data);
    els.apiKeyInput.value = '';
    showSettingsFeedback('Settings saved.', true);
  } catch (err) {
    showSettingsFeedback('Failed to save settings.', false);
  } finally {
    els.saveSettingsBtn.disabled = false;
  }
}

async function removeApiKey() {
  try {
    const res = await fetch('/api/settings', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ clearApiKey: true })
    });
    const data = await res.json();
    state.settings = data;
    updateSettingsUI(data);
    showSettingsFeedback('API key removed from local database.', true);
  } catch (err) {
    showSettingsFeedback('Could not remove API key.', false);
  }
}

async function testConnection() {
  els.testKeyBtn.disabled = true;
  showSettingsFeedback('Testing Gemini connection...', true);
  try {
    if (els.apiKeyInput.value.trim()) {
      await saveSettings();
    }
    const res = await fetch('/api/settings/test', { method: 'POST' });
    const data = await res.json();
    showSettingsFeedback(data.message, data.ok);
  } catch (err) {
    showSettingsFeedback('Connection test failed.', false);
  } finally {
    els.testKeyBtn.disabled = false;
  }
}

async function reindexItems() {
  els.reindexBtn.disabled = true;
  showSettingsFeedback('Queuing pending and failed items...', true);
  try {
    const res = await fetch('/api/items/reindex', { method: 'POST' });
    const data = await res.json();
    if (!res.ok) {
      showSettingsFeedback(data.error || 'Re-index failed.', false);
      return;
    }
    showSettingsFeedback(`Queued ${data.queuedCount} item(s) for background Gemini indexing.`, true);
    await loadItems(true);
    loadSettings();
  } catch (err) {
    showSettingsFeedback('Re-index failed.', false);
  } finally {
    els.reindexBtn.disabled = false;
  }
}

// ─── Pending Attachments ────────────────────────────────────────────────────

function handlePaste(e) {
  if (!e.clipboardData || !e.clipboardData.items) return;
  const files = [];
  for (const item of e.clipboardData.items) {
    if (item.kind === 'file') {
      const f = item.getAsFile();
      if (f) {
        const ext = f.type.split('/')[1] || 'png';
        const named = f.name && f.name !== 'image.png'
          ? f
          : new File([f], `pasted-${Date.now()}.${ext}`, { type: f.type });
        files.push(named);
      }
    }
  }
  if (files.length > 0) {
    addPendingFiles(files);
    showToast(`Attached ${files.length} pasted file${files.length > 1 ? 's' : ''}`);
  }
}

function addPendingFiles(fileList) {
  for (const file of fileList) state.pendingFiles.push(file);
  renderPendingAttachments();
}

function removePendingFile(index) {
  state.pendingFiles.splice(index, 1);
  renderPendingAttachments();
}

function renderPendingAttachments() {
  if (state.pendingFiles.length === 0) {
    els.pendingAttachments.classList.add('hidden');
    els.pendingAttachments.innerHTML = '';
    return;
  }

  els.pendingAttachments.classList.remove('hidden');
  els.pendingAttachments.innerHTML = '';

  state.pendingFiles.forEach((file, idx) => {
    const chip = document.createElement('div');
    chip.className = 'pending-chip';

    if (file.type.startsWith('image/')) {
      const img = document.createElement('img');
      img.src = URL.createObjectURL(file);
      img.alt = file.name;
      chip.appendChild(img);
    }

    const name = document.createElement('span');
    name.className = 'pending-chip-name';
    name.textContent = file.name;
    chip.appendChild(name);

    const rm = document.createElement('button');
    rm.type = 'button';
    rm.textContent = '×';
    rm.title = 'Remove';
    rm.addEventListener('click', () => removePendingFile(idx));
    chip.appendChild(rm);

    els.pendingAttachments.appendChild(chip);
  });
}

// ─── Sorting, Grouping & Rendering ──────────────────────────────────────────

function sortItemsClient(items) {
  const list = [...items];
  const sort = state.sort;
  list.sort((a, b) => {
    if (a.isPinned !== b.isPinned) return a.isPinned ? -1 : 1;
    if (sort === 'created_asc') return (a.createdAt || '').localeCompare(b.createdAt || '');
    if (sort === 'updated_desc') return (b.updatedAt || b.createdAt || '').localeCompare(a.updatedAt || a.createdAt || '');
    if (sort === 'updated_asc') return (a.updatedAt || a.createdAt || '').localeCompare(b.updatedAt || b.createdAt || '');
    if (sort === 'name_asc') return (a.content || '').trim().toLowerCase().localeCompare((b.content || '').trim().toLowerCase());
    if (sort === 'name_desc') return (b.content || '').trim().toLowerCase().localeCompare((a.content || '').trim().toLowerCase());
    return (b.createdAt || '').localeCompare(a.createdAt || '');
  });
  return list;
}

function formatDateGroupLabel(iso) {
  const d = new Date(iso);
  const now = new Date();
  const startOfDay = (dt) => new Date(dt.getFullYear(), dt.getMonth(), dt.getDate()).getTime();
  const diffDays = Math.round((startOfDay(now) - startOfDay(d)) / 86400000);

  if (diffDays === 0) return 'Today';
  if (diffDays === 1) return 'Yesterday';
  return d.toLocaleDateString(undefined, { weekday: 'short', month: 'short', day: 'numeric', year: 'numeric' });
}

function renderGroupedItems(items, isMatchView) {
  els.itemsContainer.innerHTML = '';
  const showEmpty = !isMatchView && items.length === 0;
  els.emptyState.classList.toggle('hidden', !showEmpty);
  if (items.length === 0) return;

  const sorted = sortItemsClient(items);
  const isDateSort = state.sort.startsWith('created_') || state.sort.startsWith('updated_');
  const dateField = state.sort.startsWith('updated_') ? 'updatedAt' : 'createdAt';

  const groups = [];
  const pinned = sorted.filter((i) => i.isPinned);
  const rest = sorted.filter((i) => !i.isPinned);

  if (pinned.length > 0) {
    groups.push({ label: 'Pinned', isPinned: true, items: pinned });
  }

  if (isDateSort) {
    const map = new Map();
    for (const item of rest) {
      const label = formatDateGroupLabel(item[dateField] || item.createdAt);
      if (!map.has(label)) map.set(label, []);
      map.get(label).push(item);
    }
    for (const [label, groupItems] of map.entries()) {
      groups.push({ label, isPinned: false, items: groupItems });
    }
  } else if (rest.length > 0) {
    const label = state.sort === 'name_asc' ? 'Sorted A → Z' : 'Sorted Z → A';
    groups.push({ label, isPinned: false, items: rest });
  }

  for (const group of groups) {
    const section = document.createElement('div');
    section.className = 'group-section';

    const header = document.createElement('div');
    header.className = `group-header${group.isPinned ? ' pinned' : ''}`;
    header.innerHTML = `${group.isPinned ? '📌 ' : ''}<span>${escapeHtml(group.label)}</span><span class="group-count">${group.items.length}</span>`;
    section.appendChild(header);

    const grid = document.createElement('div');
    grid.className = 'group-items';
    for (const item of group.items) {
      grid.appendChild(createItemCard(item, isMatchView));
    }
    section.appendChild(grid);
    els.itemsContainer.appendChild(section);
  }
}

function createItemCard(item, isMatchView) {
  const card = document.createElement('article');
  card.className = `item-card${isMatchView ? ' matched' : ''}${item.isPinned ? ' pinned' : ''}`;
  card.dataset.itemId = item.id;

  const body = document.createElement('div');
  body.className = 'item-body';

  if (item.content && item.content.trim()) {
    const contentDiv = document.createElement('div');
    contentDiv.className = 'item-content';
    contentDiv.innerHTML = linkifySafe(item.content);
    body.appendChild(contentDiv);
  } else if (item.attachments && item.attachments.length > 0 && state.view === 'simple-list') {
    const contentDiv = document.createElement('div');
    contentDiv.className = 'item-content';
    contentDiv.textContent = item.attachments.map((a) => a.originalName).join(', ');
    body.appendChild(contentDiv);
  }

  if (item.attachments && item.attachments.length > 0) {
    const attWrap = document.createElement('div');
    attWrap.className = 'item-attachments';
    for (const att of item.attachments) {
      if (att.isImage) {
        const box = document.createElement('div');
        box.className = 'att-image-wrap';
        const img = document.createElement('img');
        img.src = att.url;
        img.alt = att.originalName;
        img.loading = 'lazy';
        box.appendChild(img);
        box.addEventListener('click', () => openLightbox(att.url, att.originalName));
        attWrap.appendChild(box);
      } else {
        const link = document.createElement('a');
        link.className = 'att-file-pill';
        link.href = att.url;
        link.target = '_blank';
        link.rel = 'noopener noreferrer';
        link.innerHTML = `<span>${escapeHtml(att.originalName)}</span><span class="att-file-size">${formatBytes(att.sizeBytes)}</span>`;
        attWrap.appendChild(link);
      }
    }
    body.appendChild(attWrap);
  }

  if (item.aiSummary) {
    const summaryDiv = document.createElement('div');
    summaryDiv.className = 'item-summary';
    summaryDiv.innerHTML = `<strong>AI note:</strong> ${escapeHtml(item.aiSummary)}`;
    body.appendChild(summaryDiv);
  }

  card.appendChild(body);

  // Meta + Actions
  const meta = document.createElement('div');
  meta.className = 'item-meta';

  const left = document.createElement('div');
  left.className = 'item-meta-left';

  const badge = document.createElement('span');
  badge.className = 'type-badge';
  badge.textContent = item.itemType || 'text';
  left.appendChild(badge);

  const time = document.createElement('span');
  const displayIso = state.sort.startsWith('updated_') ? (item.updatedAt || item.createdAt) : item.createdAt;
  time.textContent = formatRelativeTime(displayIso);
  time.title = `Created: ${new Date(item.createdAt).toLocaleString()}\nModified: ${new Date(item.updatedAt || item.createdAt).toLocaleString()}`;
  left.appendChild(time);

  // Processing Status Badge
  const statusPill = document.createElement('span');
  const st = item.status || (item.hasEmbedding ? 'indexed' : 'pending');
  statusPill.className = `status-pill ${st}`;
  if (st === 'indexed') {
    statusPill.textContent = 'Indexed';
  } else if (st === 'failed') {
    statusPill.textContent = 'Failed';
    statusPill.title = item.statusError || 'Indexing failed. Click Retry Indexing.';
  } else {
    statusPill.textContent = 'Pending';
    statusPill.title = item.statusError || 'Waiting for background Gemini indexing...';
  }
  left.appendChild(statusPill);

  const actions = document.createElement('div');
  actions.className = 'item-actions';

  if (st === 'failed' || (st === 'pending' && state.settings?.hasKey)) {
    const retryBtn = document.createElement('button');
    retryBtn.type = 'button';
    retryBtn.className = 'item-action-btn retry';
    retryBtn.textContent = st === 'failed' ? 'Retry Indexing' : 'Retry';
    retryBtn.addEventListener('click', () => retryItem(item.id));
    actions.appendChild(retryBtn);
  }

  const pinBtn = document.createElement('button');
  pinBtn.type = 'button';
  pinBtn.className = `item-action-btn pin${item.isPinned ? ' active' : ''}`;
  pinBtn.textContent = item.isPinned ? 'Unpin' : 'Pin';
  pinBtn.addEventListener('click', () => togglePin(item));
  actions.appendChild(pinBtn);

  const editBtn = document.createElement('button');
  editBtn.type = 'button';
  editBtn.className = 'item-action-btn';
  editBtn.textContent = 'Edit';
  editBtn.addEventListener('click', () => openEditModal(item));
  actions.appendChild(editBtn);

  if (item.content && state.view !== 'small') {
    const copyBtn = document.createElement('button');
    copyBtn.type = 'button';
    copyBtn.className = 'item-action-btn';
    copyBtn.textContent = 'Copy';
    copyBtn.addEventListener('click', () => {
      navigator.clipboard.writeText(item.content).then(() => showToast('Copied to clipboard'));
    });
    actions.appendChild(copyBtn);
  }

  const delBtn = document.createElement('button');
  delBtn.type = 'button';
  delBtn.className = 'item-action-btn delete';
  delBtn.textContent = 'Delete';
  delBtn.addEventListener('click', () => deleteItem(item.id));
  actions.appendChild(delBtn);

  meta.appendChild(left);
  meta.appendChild(actions);
  card.appendChild(meta);

  return card;
}

// ─── Helpers ────────────────────────────────────────────────────────────────

function autoResizeTextarea() {
  els.captureInput.style.height = 'auto';
  els.captureInput.style.height = Math.min(els.captureInput.scrollHeight, 300) + 'px';
}

function openLightbox(src, caption) {
  els.lightboxImg.src = src;
  els.lightboxCaption.textContent = caption || '';
  els.lightbox.classList.remove('hidden');
}

function closeLightbox() {
  els.lightbox.classList.add('hidden');
  els.lightboxImg.src = '';
}

function showToast(msg) {
  els.toast.textContent = msg;
  els.toast.classList.remove('hidden');
  clearTimeout(state.toastTimer);
  state.toastTimer = setTimeout(() => els.toast.classList.add('hidden'), 2400);
}

function escapeHtml(str) {
  return String(str)
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function linkifySafe(text) {
  const escaped = escapeHtml(text);
  return escaped.replace(
    /(https?:\/\/[^\s<>"')]+)/gi,
    (url) => `<a href="${url}" target="_blank" rel="noopener noreferrer">${url}</a>`
  );
}

function renderSafeMarkdown(md) {
  const lines = String(md).split(/\r?\n/);
  const out = [];
  let inList = false;

  const formatInline = (s) => {
    let html = escapeHtml(s);
    html = html.replace(/`([^`]+)`/g, '<code>$1</code>');
    html = html.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
    html = html.replace(/\[([^\]]+)\]\((https?:\/\/[^\s)]+)\)/g, '<a href="$2" target="_blank" rel="noopener noreferrer">$1</a>');
    html = html.replace(/(^|[\s(])(https?:\/\/[^\s<>"')]+)/g, '$1<a href="$2" target="_blank" rel="noopener noreferrer">$2</a>');
    return html;
  };

  for (const rawLine of lines) {
    const line = rawLine.trim();
    const bulletMatch = line.match(/^[-*•]\s+(.*)$/);
    if (bulletMatch) {
      if (!inList) { out.push('<ul>'); inList = true; }
      out.push(`<li>${formatInline(bulletMatch[1])}</li>`);
    } else {
      if (inList) { out.push('</ul>'); inList = false; }
      if (line.length > 0) out.push(`<p>${formatInline(line)}</p>`);
    }
  }
  if (inList) out.push('</ul>');
  return out.join('');
}

function formatBytes(bytes) {
  if (!bytes || bytes < 1024) return `${bytes || 0} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

function formatRelativeTime(iso) {
  const date = new Date(iso);
  const diffSec = Math.floor((Date.now() - date.getTime()) / 1000);
  if (diffSec < 45) return 'just now';
  const diffMin = Math.floor(diffSec / 60);
  if (diffMin < 60) return `${diffMin}m ago`;
  const diffHr = Math.floor(diffMin / 60);
  if (diffHr < 24) return `${diffHr}h ago`;
  const diffDay = Math.floor(diffHr / 24);
  if (diffDay < 7) return `${diffDay}d ago`;
  return date.toLocaleDateString();
}
