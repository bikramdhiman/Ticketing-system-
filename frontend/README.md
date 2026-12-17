# Ticketing frontend

Angular 22 with NgRx. In development it talks to the gateway through the dev server, which forwards `/api/...`
(see `proxy.conf.json`), so no CORS setup is needed.

```powershell
npm install
npm start        # http://localhost:4200  (needs the backend running, see the main README)
npm test         # unit and component tests, no browser needed
npm run build    # production build
```

Notes: [docs/learning/11-12-frontend.md](../docs/learning/11-12-frontend.md)
