\set ON_ERROR_STOP on
BEGIN;
-- Reuse the installation's original bootstrap identity solely for controlled owner migration.
DO $$
BEGIN
  IF current_database() <> 'pocketrankingsaccount' OR current_user <> 'pocketrankingsaccount'
  THEN RAISE EXCEPTION 'Unexpected product database or bootstrap identity'; END IF;
  IF NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname='pocketrankings_migrator') THEN
    CREATE ROLE pocketrankings_migrator NOLOGIN NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
  END IF;
  IF NOT EXISTS(SELECT 1 FROM pg_roles WHERE rolname='pocketrankings_runtime') THEN
    CREATE ROLE pocketrankings_runtime NOLOGIN NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
  END IF;
  IF EXISTS(SELECT 1 FROM pg_roles r WHERE r.rolname IN ('pocketrankings_migrator','pocketrankings_runtime')
      AND (r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls OR r.rolinherit
           OR EXISTS(SELECT 1 FROM pg_auth_members m WHERE member=r.oid)))
  THEN RAISE EXCEPTION 'Unexpected elevated product role or membership'; END IF;
END $$;

ALTER DATABASE pocketrankingsaccount OWNER TO pocketrankings_migrator;
REVOKE ALL ON DATABASE pocketrankingsaccount FROM PUBLIC,pocketrankings_runtime;
GRANT CONNECT ON DATABASE pocketrankingsaccount TO pocketrankings_runtime;
-- Product runtimes cannot connect to default maintenance databases.
REVOKE CONNECT,TEMPORARY ON DATABASE postgres,template1 FROM PUBLIC,pocketrankings_runtime;
REVOKE CREATE ON SCHEMA public FROM PUBLIC,pocketrankings_runtime;

-- Transfer only the known product schemas and their existing objects. Reject unrelated or unexpected ownership.
DO $$
DECLARE item record; object_kind text;
BEGIN
  FOR item IN SELECT n.nspname,pg_get_userbyid(n.nspowner) AS owner FROM pg_namespace n
                WHERE n.nspname IN ('idn','secu','comm','data','billing','pr_deployment')
  LOOP
    IF item.owner NOT IN ('pocketrankingsaccount','pocketrankings_migrator') THEN
      RAISE EXCEPTION 'Unexpected schema owner in product database';
    END IF;
    EXECUTE format('ALTER SCHEMA %I OWNER TO pocketrankings_migrator',item.nspname);
  END LOOP;
  FOR item IN SELECT n.nspname,c.relname,c.relkind,pg_get_userbyid(c.relowner) AS owner
       FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
       WHERE n.nspname IN ('idn','secu','comm','data','billing','pr_deployment') AND c.relkind IN ('r','p','v','m','f')
  LOOP
    IF item.owner NOT IN ('pocketrankingsaccount','pocketrankings_migrator') THEN
      RAISE EXCEPTION 'Unexpected relation owner in product database';
    END IF;
    object_kind := CASE item.relkind WHEN 'v' THEN 'VIEW' WHEN 'm' THEN 'MATERIALIZED VIEW'
                       WHEN 'f' THEN 'FOREIGN TABLE' ELSE 'TABLE' END;
    EXECUTE format('ALTER %s %I.%I OWNER TO pocketrankings_migrator',object_kind,item.nspname,item.relname);
  END LOOP;
  FOR item IN SELECT n.nspname,c.relname,pg_get_userbyid(c.relowner) AS owner
       FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
       WHERE n.nspname IN ('idn','secu','comm','data','billing','pr_deployment') AND c.relkind='S'
  LOOP
    IF item.owner NOT IN ('pocketrankingsaccount','pocketrankings_migrator') THEN
      RAISE EXCEPTION 'Unexpected sequence owner in product database';
    END IF;
    IF item.owner <> 'pocketrankings_migrator' THEN
      EXECUTE format('ALTER SEQUENCE %I.%I OWNER TO pocketrankings_migrator',item.nspname,item.relname);
    END IF;
  END LOOP;
  FOR item IN SELECT n.nspname,p.proname,pg_get_function_identity_arguments(p.oid) AS arguments,
                           pg_get_userbyid(p.proowner) AS owner
       FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname IN ('idn','secu','comm','data','billing','pr_deployment')
  LOOP
    IF item.owner NOT IN ('pocketrankingsaccount','pocketrankings_migrator') THEN
      RAISE EXCEPTION 'Unexpected routine owner in product database';
    END IF;
    EXECUTE format('ALTER ROUTINE %I.%I(%s) OWNER TO pocketrankings_migrator',item.nspname,item.proname,item.arguments);
  END LOOP;
END $$;
COMMIT;
