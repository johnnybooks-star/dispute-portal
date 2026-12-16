# Developer shortcuts. On Windows run them from WSL or Git Bash, or use the commands inside each target directly.

.DEFAULT_GOAL := help
.PHONY: help up up-signin sign-in-smoke down nuke logs test e2e kind

# k6 for the load test, pinned by digest like every other image.
K6_IMAGE := grafana/k6:2.4.0@sha256:d41bb79cd8de5a7ad619b53570e3712633e8bff0937010a5c6c57a4747e7a276

help: ## List the available commands
	@grep -E '^[a-z-]+:.*## ' $(MAKEFILE_LIST) | awk 'BEGIN {FS = ":.*## "} {printf "  make %-13s %s\n", $$1, $$2}'

up: env-secrets ## Build and start the full stack, and wait until every service is healthy
	docker compose up --build --detach --wait
	@echo "Web app: http://localhost:8080   Grafana: http://localhost:3000"

up-signin: env-secrets ## Start the stack with real sign-in through Keycloak instead of the demo identity
	@for key in KEYCLOAK_ADMIN_PASSWORD SIGNIN_CLIENT_SECRET DEMO_USER_PASSWORD; do \
		if ! grep -q "^$$key=." .env; then \
			value=$$(openssl rand -hex 16) && test -n "$$value" || { echo "openssl could not generate a secret" >&2; exit 1; }; \
			sed -i.bak "/^$$key=/d" .env && rm -f .env.bak && echo "$$key=$$value" >> .env; \
			echo "Added $$key to .env."; \
		fi; \
	done
	docker compose -f docker-compose.yml -f docker-compose.signin.yml up --build --detach --wait
	@echo "Web app: http://localhost:8080   Keycloak: http://localhost:8180"
	@echo "Sign in as thandiwe, lerato, sipho or johan, with DEMO_USER_PASSWORD from .env."

# An .env made before a secret was added lacks it, and compose would refuse to start. This adds any generated secret
# that is missing or empty, and leaves every other line, and every value already set, as it is.
.PHONY: env-secrets
env-secrets: .env
	@for key in IDENTITY_SIGNING_KEY VALKEY_GATEWAY_PASSWORD VALKEY_API_PASSWORD MESSAGING_PROVIDER_KEY EVIDENCE_API_SECRET EVIDENCE_ADMIN_SECRET; do \
		if ! grep -q "^$$key=." .env; then \
			value=$$(openssl rand -hex 32) && test -n "$$value" || { echo "openssl could not generate a secret" >&2; exit 1; }; \
			sed -i.bak "/^$$key=/d" .env && rm -f .env.bak && echo "$$key=$$value" >> .env; \
			echo "Added $$key to .env."; \
		fi; \
	done

sign-in-smoke: ## Prove sign-in end to end against the stack started with make up-signin
	scripts/sign-in-smoke.sh

down: ## Stop the stack, keeping the database volume
	docker compose -f docker-compose.yml -f docker-compose.signin.yml down

nuke: ## Stop the stack and delete its volumes
	docker compose -f docker-compose.yml -f docker-compose.signin.yml down --volumes

logs: ## Follow the logs of every service
	docker compose logs --follow

test: ## Run every back-end and front-end check that CI runs
	dotnet test --solution DisputePortal.slnx
	npm --prefix web ci
	npm --prefix web run lint
	npm --prefix web run lint:rules
	npm --prefix web run verify:npm-settings
	npm --prefix web run build
	python3 tests/BuildingBlocks.Tests/Auditing/verify-audit-vectors.py

# The browser tests lodge real disputes, so each run gets a fresh demo container, removed afterwards even on failure.
e2e: ## Run the browser tests against a fresh single-container demo on port 8081
	docker build -t dispute-portal .
	docker rm --force dispute-portal-e2e 2>/dev/null || true
	docker run --detach --name dispute-portal-e2e -p 127.0.0.1:8081:8080 dispute-portal
	@until [ "$$(docker inspect --format '{{.State.Health.Status}}' dispute-portal-e2e)" = healthy ]; do sleep 2; done
	npm --prefix web ci --ignore-scripts
	npx --prefix web playwright install chromium
	E2E_BASE_URL=http://localhost:8081 npm --prefix web run e2e; status=$$?; docker rm --force dispute-portal-e2e > /dev/null; exit $$status

load: env-secrets ## Drive the running stack with the client's journey and check it against the SLOs (docs/slo.md)
	GATEWAY_READS_PER_MINUTE=1000000 GATEWAY_CHANGES_PER_MINUTE=1000000 GATEWAY_LODGINGS_PER_MINUTE=1000000 docker compose up --detach --wait gateway
	docker run --rm --network host --volume "$(CURDIR)/ops/load:/load:ro" --env BASE_URL=http://localhost:8080 \
		$(K6_IMAGE) run --quiet /load/client-journey.js; status=$$?; \
		docker compose up --detach --wait gateway; \
		$(MAKE) --no-print-directory clear-rate-limits; exit $$status

# The rate-limit counts live in Valkey and outlast a gateway restart, so the load test's own traffic would otherwise
# leave the demo client over its normal budget. The password goes in through the environment, not the command line.
.PHONY: clear-rate-limits
clear-rate-limits: .env
	docker compose exec -T -e VALKEYCLI_AUTH="$$(sed -n 's/^VALKEY_GATEWAY_PASSWORD=//p' .env)" valkey sh -c \
		'valkey-cli --no-auth-warning --user gateway --scan --pattern "dp:gateway:rate:*" \
		| xargs -r valkey-cli --no-auth-warning --user gateway DEL >/dev/null'

kind: ## Install the Helm chart on a throwaway kind cluster and prove it end to end
	scripts/kind-smoke.sh

# Creates .env on first use with random local secrets: the four database passwords, the audit fingerprint key and the
# identity signing key.
# umask 077 makes the file readable by its owner only.
.env:
	@owner=$$(openssl rand -hex 16) && app=$$(openssl rand -hex 16) && worker=$$(openssl rand -hex 16) \
		&& notifications=$$(openssl rand -hex 16) && audit=$$(openssl rand -hex 32) && identity=$$(openssl rand -hex 32) \
		&& valkey_gateway=$$(openssl rand -hex 16) && valkey_api=$$(openssl rand -hex 16) \
		&& messaging=$$(openssl rand -hex 24) \
		&& test -n "$$owner" && test -n "$$app" && test -n "$$worker" && test -n "$$notifications" && test -n "$$audit" \
		&& test -n "$$identity" && test -n "$$valkey_gateway" && test -n "$$valkey_api" && test -n "$$messaging" \
		|| { echo "openssl could not generate a secret" >&2; exit 1; }; \
	umask 077 && cp .env.example .env && \
	sed -i.bak -e "s/^POSTGRES_PASSWORD=$$/POSTGRES_PASSWORD=$$owner/" -e "s/^DISPUTES_APP_PASSWORD=$$/DISPUTES_APP_PASSWORD=$$app/" \
		-e "s/^DISPUTES_WORKER_PASSWORD=$$/DISPUTES_WORKER_PASSWORD=$$worker/" \
		-e "s/^NOTIFICATIONS_PASSWORD=$$/NOTIFICATIONS_PASSWORD=$$notifications/" \
		-e "s/^AUDIT_FINGERPRINT_KEY=$$/AUDIT_FINGERPRINT_KEY=$$audit/" \
		-e "s/^IDENTITY_SIGNING_KEY=$$/IDENTITY_SIGNING_KEY=$$identity/" \
		-e "s/^VALKEY_GATEWAY_PASSWORD=$$/VALKEY_GATEWAY_PASSWORD=$$valkey_gateway/" \
		-e "s/^VALKEY_API_PASSWORD=$$/VALKEY_API_PASSWORD=$$valkey_api/" \
		-e "s/^MESSAGING_PROVIDER_KEY=$$/MESSAGING_PROVIDER_KEY=$$messaging/" .env && \
	rm -f .env.bak
	@echo "Created .env with generated local secrets."
