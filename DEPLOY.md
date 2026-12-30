# Deploy DumpBox for Free (\$0/month) — Access From Phone Anywhere

Follow these 4 steps to host **DumpBox** 24/7 on **Render + Supabase** so you can dump notes, links, files, and screenshots from your phone even when your PC is off.

---

## Step 1: Set Up Supabase (Free Postgres + File Storage)

1. Sign up at [supabase.com](https://supabase.com) and click **New Project**.
2. Save the **Database Password** you choose.
3. Once created:
   - **Database URL:** Go to **Connect** (or **Project Settings → Database → Connection string → URI**) and copy the **Session pooler** or **Transaction pooler** URI (`postgresql://...`). *(Use IPv4-compatible pooler URL for best compatibility with Render.)*
   - **Storage bucket:** Go to **Storage → New bucket**, name it `dumpbox`, leave it **Private**, and create it.
   - **API keys:** Go to **Project Settings → API** and copy:
     - **Project URL** (`https://xxxx.supabase.co`)
     - **`service_role` key** (keep this secret — only put it in Render env vars).

*(DumpBox automatically creates all database tables on first startup.)*

---

## Step 2: Push `smart-inbox` to GitHub

Create a **private** GitHub repository (e.g., `dumpbox`) and push the `smart-inbox` folder:

```powershell
cd e:\antigravity\flow\smart-inbox
git init
git add .
git commit -m "Initial DumpBox cloud-ready release"
git branch -M main
git remote add origin https://github.com/<your-username>/dumpbox.git
git push -u origin main
```

---

## Step 3: Deploy on Render (Free Docker Hosting)

1. Sign up at [render.com](https://render.com) with GitHub.
2. Click **New → Web Service** and select your `dumpbox` repo.
3. Choose:
   - **Language / Runtime:** `Docker`
   - **Instance Type:** `Free`
4. Under **Environment Variables**, add:
   - `DATABASE_URL` = your Supabase Postgres URI
   - `SUPABASE_URL` = your Supabase Project URL
   - `SUPABASE_SERVICE_KEY` = your Supabase `service_role` key
   - `SUPABASE_BUCKET` = `dumpbox`
   - `APP_PASSWORD` = your chosen password or PIN for unlocking DumpBox
   - `GEMINI_API_KEY` = *(optional — or enter it inside the app Settings)*
5. Click **Create Web Service**. After ~2 minutes, Render gives you a live HTTPS URL like:
   `https://dumpbox-xxxx.onrender.com`

---

## Step 4: Install on Your Phone (PWA)

- **Android (Chrome):** Open your Render URL → sign in with `APP_PASSWORD` → tap the menu (**⋮**) → **Add to Home screen / Install app**.
  - On Android, DumpBox also appears in your system **Share** menu so you can share links/text straight from any app!
- **iPhone / iPad (Safari):** Open your Render URL → sign in → tap **Share** → **Add to Home Screen**.

---

## Step 5: Remove the 30–60s Wake-Up Delay (Keep It Instant)

Render's free tier sleeps after 15 minutes of inactivity. Set up **one** of these free pingers so DumpBox opens instantly every time (even if you only use it once a day):

### Option A: cron-job.org (Recommended — exact 10-min schedule)
1. Create a free account at [cron-job.org](https://cron-job.org).
2. Click **Create Cronjob**.
3. **URL:** `https://<your-app>.onrender.com/health`
4. **Schedule:** Every **10 minutes**.
5. *(Optional, keeps Supabase from pausing after 7 days too)* Add a second cron job hitting `https://<your-app>.onrender.com/health?db=1` **once a day**.

### Option B: Built-in GitHub Actions Workflow
This repo already includes `.github/workflows/keep-alive.yml`.
1. Open your GitHub repo → **Settings → Secrets and variables → Actions → Variables**.
2. Add a variable named `RENDER_APP_URL` set to `https://<your-app>.onrender.com` (no trailing slash).
3. GitHub will automatically ping `/health` every ~10 minutes. *(Note: GitHub Actions schedules can occasionally lag by a few minutes, so **cron-job.org** is slightly more reliable.)*

---

## Notes on Free-Tier Limits
- **Render Free:** 750 free hours/month — enough for one service kept awake 24/7.
- **Supabase Free:** 500 MB database + 1 GB file storage. Pauses after 7 days of zero activity (the daily `/health?db=1` ping prevents this automatically).
- **Local PC Dev:** Running `dotnet run` locally without those env vars continues to use local SQLite (`data/inbox.db`) and `data/uploads/` with no login screen.
