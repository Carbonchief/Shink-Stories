-- Run on an isolated database with the renewal reference migration applied.
begin;
do $$
declare
    owner_id uuid;
    agreement uuid;
    duplicate_id uuid;
    due timestamptz := now() + interval '1 month';
    data jsonb := '{"domain":"live","amount":7900,"currency":"ZAR","customer":{"email":"test@example.org"},
                    "authorization":{"authorization_code":"AUTH_test"}}';
    invoice jsonb := data || '{"paid":1,"transaction":{"status":"success","currency":"ZAR","reference":"old-ref"},
                              "subscription":{"subscription_code":"SUB_original"}}'::jsonb;
    current_invoice jsonb := jsonb_set(jsonb_set(invoice, '{transaction,reference}', '"new-ref"'),
                                      '{subscription,next_payment_date}', to_jsonb(due));
    scenario text;
begin
    insert into public.subscribers(email) values ('test@example.org') returning subscriber_id into owner_id;
    insert into public.subscriptions(subscriber_id,tier_code,provider,provider_payment_id,provider_token,
                                     status,subscribed_at,next_renewal_at,billing_amount_zar)
    values (owner_id,'all_stories_monthly','paystack','SUB_original','AUTH_test','failed',now()-interval '2 months',
            now()-interval '1 month',79) returning subscription_id into agreement;
    insert into public.subscriptions(subscriber_id,tier_code,provider,provider_payment_id,provider_token,
                                     status,subscribed_at,next_renewal_at,billing_amount_zar)
    values (owner_id,'all_stories_monthly','paystack','old-ref','AUTH_test','active',now()-interval '1 month',
            now()-interval '1 hour',79) returning subscription_id into duplicate_id;

    insert into public.subscription_events(subscription_id,provider,provider_payment_id,provider_transaction_id,
        event_type,event_status,processing_status,processing_error,event_dedupe_key,payload)
    values
        (duplicate_id,'paystack','old-ref','123','charge.success','success','processed',null,'renewal-charge',
         jsonb_build_object('data',data || '{"reference":"old-ref","metadata":{"invoice_action":"create"}}'::jsonb)),
        (null,'paystack','SUB_original','old-ref','invoice.create','success','failed',
         'Could not upsert Paystack subscription record.','old-invoice',jsonb_build_object('data',invoice)),
        (null,'paystack','SUB_original','new-ref','invoice.update','success','processing',null,'new-invoice',
         jsonb_build_object('data',current_invoice));

    foreach scenario in array array['unpaid','wrong_agreement','real_subscription','amount_mismatch','ambiguous','rollback'] loop
        begin
            case scenario
                when 'unpaid' then
                    update public.subscription_events set payload = jsonb_set(payload,'{data,paid}','0')
                    where event_dedupe_key = 'new-invoice';
                when 'wrong_agreement' then
                    update public.subscription_events set payload = jsonb_set(payload,'{data,subscription,subscription_code}','"SUB_other"')
                    where event_dedupe_key = 'old-invoice';
                when 'real_subscription' then
                    update public.subscriptions set provider_payment_id = 'SUB_other' where subscription_id = duplicate_id;
                when 'amount_mismatch' then
                    update public.subscription_events set payload = jsonb_set(payload,'{data,amount}','5500')
                    where event_dedupe_key = 'renewal-charge';
                when 'ambiguous' then
                    insert into public.subscription_events(provider,provider_payment_id,provider_transaction_id,
                        event_type,event_status,processing_status,processing_error,event_dedupe_key,payload)
                    select provider,provider_payment_id,provider_transaction_id,'invoice.update',event_status,
                           processing_status,processing_error,'another-invoice',payload
                    from public.subscription_events where event_dedupe_key = 'old-invoice';
                when 'rollback' then
                    -- Force a separate constraint error after the trigger ran.
                    insert into public.subscriptions(subscriber_id,tier_code,provider,provider_payment_id,provider_transaction_id,status,subscribed_at)
                    values (owner_id,'all_stories_monthly','paystack','SUB_collision','new-ref','failed',now());
            end case;
            update public.subscriptions set status='active', next_renewal_at=due, provider_transaction_id='new-ref'
            where subscription_id=agreement;
            raise exception 'Expected conflict for %', scenario;
        exception when unique_violation then
            assert (select status='active' and provider_token='AUTH_test' from public.subscriptions where subscription_id=duplicate_id);
            assert (select processing_status='failed' from public.subscription_events where event_dedupe_key='old-invoice');
        end;
    end loop;

    for attempt in 1..2 loop
        update public.subscriptions set status='active', next_renewal_at=due, provider_transaction_id='new-ref'
        where subscription_id=agreement;
        assert (select status='active' and next_renewal_at=due from public.subscriptions where subscription_id=agreement);
        assert (select status='cancelled' and provider_token is null and provider_transaction_id is null
                from public.subscriptions where subscription_id=duplicate_id);
        assert (select count(*)=2 from public.subscription_events where subscription_id=agreement
                and processing_status='processed' and processing_error is null and provider_payment_id='SUB_original');
        assert (select processing_status='processing' from public.subscription_events where event_dedupe_key='new-invoice');
    end loop;
end $$;
rollback;
