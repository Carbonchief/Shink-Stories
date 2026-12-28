-- Isolated PostgreSQL database only, after the reconciliation migration.
begin;
do $$
declare
    owner_id uuid;
    agreement uuid;
    failure uuid;
    due timestamptz := now() - interval '2 days';
    run_date date := (due at time zone 'Africa/Johannesburg')::date + 31;
    scenario text;
begin
    insert into public.subscribers(email) values ('renewal@example.org') returning subscriber_id into owner_id;
    insert into public.subscriptions(subscriber_id,tier_code,provider,provider_payment_id,provider_transaction_id,
        provider_token,status,subscribed_at,next_renewal_at,billing_amount_zar,billing_period_months)
    values (owner_id,'all_stories_monthly','payfast','ref01','100','original','active',due-interval '1 month',due,55,1)
    returning subscription_id into agreement;
    insert into public.payment_webhook_failures(provider,event_type,event_status,provider_payment_id,
        provider_transaction_id,failure_stage,error_message,payload)
    values ('payfast','payfast_itn','COMPLETE','ref01','101','signature-validation','test',
        '{"token":"original","amount_gross":"55.00","m_payment_id":"ref01","pf_payment_id":"101"}')
    returning failure_id into failure;

    if has_table_privilege('authenticated','public.payfast_renewal_candidates','select')
       or has_function_privilege('anon','public.apply_verified_payfast_renewal(uuid,uuid,text,text,text,numeric,date)','execute')
    then raise exception 'Reconciliation must be private'; end if;

    foreach scenario in array array['cancelled','closed','mismatch','old','unconfirmed','wrong_period','different_token'] loop
        begin
            case scenario
                when 'cancelled' then update public.subscriptions set cancelled_at=now() where subscription_id=agreement;
                when 'closed' then update public.subscribers set disabled_at=now() where subscriber_id=owner_id;
                when 'mismatch' then update public.subscriptions set billing_amount_zar=79 where subscription_id=agreement;
                when 'old' then update public.subscriptions set provider_transaction_id='102' where subscription_id=agreement;
                when 'unconfirmed' then update public.payment_webhook_failures set failure_stage='validation' where failure_id=failure;
                when 'wrong_period' then update public.subscriptions set next_renewal_at=due-interval '1 month' where subscription_id=agreement;
                when 'different_token' then update public.subscriptions set provider_token='other' where subscription_id=agreement;
            end case;
            if public.apply_verified_payfast_renewal(failure,agreement,'ref01','101','original',55,run_date)
            then raise exception 'Unexpected recovery for %',scenario; end if;
            raise sqlstate 'ZX001';
        exception when sqlstate 'ZX001' then null;
        end;
    end loop;
    if public.apply_verified_payfast_renewal(failure,agreement,'ref01','101','original',55,run_date+31)
    then raise exception 'Multiple periods granted'; end if;
    if not public.apply_verified_payfast_renewal(failure,agreement,'ref01','101','original',55,run_date)
    then raise exception 'Valid payment rejected'; end if;
    if public.apply_verified_payfast_renewal(failure,agreement,'ref01','101','original',55,run_date)
    then raise exception 'Duplicate applied'; end if;
    if not exists (select from public.subscriptions where subscription_id=agreement and provider_transaction_id='101'
        and next_renewal_at at time zone 'Africa/Johannesburg' = run_date + time '23:59:59'
        and tier_code='all_stories_monthly' and billing_amount_zar=55 and provider_token='original')
       or (select count(*) from public.subscription_events where subscription_id=agreement
           and event_dedupe_key='payfast:payfast_itn:txn:101' and payload->>'verification'='payfast_api') <> 1
    then raise exception 'Incorrect access or audit event'; end if;
end;
$$;
rollback;
